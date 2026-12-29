using Artas.Core.Audio;
using Whisper.net;

namespace Artas.Infrastructure.Audio;

public sealed class WhisperSpeechTranscriber : ISpeechTranscriber
{
    public const int MaxTranscriptChars = 1000;
    private const string CommandPrompt = "Команды ассистенту: docx, xlsx, pdf, txt, Steam, Terraria, Террария, Артас, запусти игру, открой папку, создай документ, создай сайт, html, css, javascript, python, json, проект, презентация, удали файл, громкость, браузер.";
    private readonly ISpeechRecognitionModelStore _modelStore;
    private readonly string _device;
    private readonly TimeSpan _unloadAfter;
    private readonly bool _modelDownloadAllowed;
    private readonly SemaphoreSlim _transcriptionLock = new(1, 1);
    private readonly object _modelLock = new();
    private WhisperFactory? _factory;
    private string? _factoryPath;
    private Timer? _unloadTimer;
    private int _activeModelUses;
    private bool _factoryResetRequired;
    private volatile bool _disposed;

    public WhisperSpeechTranscriber(ISpeechRecognitionModelStore modelStore, string device = "cpu", TimeSpan? unloadAfter = null, bool modelDownloadAllowed = true)
    {
        _modelStore = modelStore ?? throw new ArgumentNullException(nameof(modelStore));
        _device = string.IsNullOrWhiteSpace(device) ? "cpu" : device.Trim().ToLowerInvariant();
        _unloadAfter = unloadAfter ?? TimeSpan.FromSeconds(180);
        _modelDownloadAllowed = modelDownloadAllowed;
    }

    public string Name => "whisper.cpp";

    public string ModelName => _modelStore.Artifact.Name;

    public bool PreparationInProgress => _modelStore.Snapshot.Status == SpeechModelDownloadStatus.Running;

    public bool ModelReady => _modelStore.TryGetReadyModelPath(out _, out _);

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!string.Equals(_device, "cpu", StringComparison.Ordinal))
        {
            unavailableReason = "CUDA voice recognition пока не упакована; установите stt_device=cpu или дождитесь supported backend";
            return false;
        }

        if (_modelStore.TryGetReadyModelPath(out _, out var modelError))
        {
            unavailableReason = null;
            return true;
        }

        unavailableReason = modelError;
        return false;
    }

    public Task PrepareAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_modelDownloadAllowed && string.Equals(_device, "cpu", StringComparison.Ordinal))
        {
            _modelStore.EnsureStarted(userInitiated: true);
        }
        return Task.CompletedTask;
    }

    public async Task<SpeechTranscriptionResult> TranscribeAsync(float[] samples, int sampleRate, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(samples);
        if (!IsAvailable(out var unavailableReason))
        {
            return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Unavailable, string.Empty, unavailableReason, Name);
        }

        if (sampleRate != 16000)
        {
            return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Failed, string.Empty, "voice capture не предоставил required 16 kHz mono float32 audio", Name);
        }

        await _transcriptionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var factory = AcquireFactoryForUse();
            var prepared = VoiceAudioPreparer.Prepare(samples, sampleRate);
            using var processor = factory.CreateBuilder()
                .WithLanguage("ru")
                .WithPrompt(CommandPrompt)
                .WithNoContext()
                .WithProbabilities()
                .WithNoSpeechThreshold(0.6f)
                .WithLogProbThreshold(-1.0f)
                .WithEntropyThreshold(2.4f)
                .WithTemperatureInc(0.2f)
                .WithBeamSearchSamplingStrategy(strategy => strategy.WithBeamSize(3))
                .Build();
            var parts = new List<string>();
            await foreach (var segment in processor.ProcessAsync(prepared, cancellationToken))
            {
                if (!string.IsNullOrWhiteSpace(segment.Text))
                {
                    parts.Add(segment.Text.Trim());
                }
            }

            var text = NormalizeTranscript(string.Join(' ', parts));
            if (text.Length == 0)
            {
                return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Empty, string.Empty, Backend: Name);
            }

            if (text.Length > MaxTranscriptChars)
            {
                return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Failed, string.Empty, "расшифровка превышает безопасный предел команды и не будет выполнена", Name);
            }

            if (VoiceTranscriptSafety.IsClearlyUnusableTranscript(text, out var rejectionReason))
            {
                return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Empty, string.Empty, rejectionReason, Name);
            }

            return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Transcribed, text, Backend: Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            MarkFactoryResetRequired();
            return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Cancelled, string.Empty, Backend: Name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DllNotFoundException or WhisperModelLoadException)
        {
            MarkFactoryResetRequired();
            return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Failed, string.Empty, SanitizeError(ex), Name);
        }
        finally
        {
            ReleaseFactoryUse();
            _transcriptionLock.Release();
        }
    }

    public void Dispose()
    {
        lock (_modelLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _factoryResetRequired = true;
            CancelUnloadTimer();
        }

        var lockAcquired = false;
        try
        {
            lockAcquired = _transcriptionLock.Wait(TimeSpan.FromSeconds(2));
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!lockAcquired)
        {
            return;
        }

        try
        {
            lock (_modelLock)
            {
                if (_activeModelUses == 0)
                {
                    DisposeLoadedFactoryNoTimerCancel();
                    _factoryResetRequired = false;
                }
            }
        }
        finally
        {
            _transcriptionLock.Release();
            _transcriptionLock.Dispose();
        }
    }

    private WhisperFactory AcquireFactoryForUse()
    {
        lock (_modelLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeModelUses++;
            try
            {
                return GetOrLoadFactory();
            }
            catch
            {
                _activeModelUses--;
                throw;
            }
        }
    }

    private void MarkFactoryResetRequired()
    {
        lock (_modelLock)
        {
            _factoryResetRequired = true;
        }
    }

    private void ReleaseFactoryUse()
    {
        lock (_modelLock)
        {
            _activeModelUses = Math.Max(0, _activeModelUses - 1);
            if (_activeModelUses != 0)
            {
                return;
            }

            if (_factoryResetRequired || _disposed)
            {
                DisposeLoadedFactoryNoTimerCancel();
                _factoryResetRequired = false;
            }
            else
            {
                ScheduleUnload();
            }
        }
    }

    private WhisperFactory GetOrLoadFactory()
    {
        lock (_modelLock)
        {
            CancelUnloadTimer();
            if (!_modelStore.TryGetReadyModelPath(out var path, out var error))
            {
                throw new InvalidOperationException(error ?? "voice-модель не готова");
            }

            if (_factory is not null && string.Equals(_factoryPath, path, StringComparison.Ordinal))
            {
                return _factory;
            }

            DisposeLoadedFactoryNoTimerCancel();
            _factory = WhisperFactory.FromPath(path);
            _factoryPath = path;
            return _factory;
        }
    }

    private void ScheduleUnload()
    {
        if (_unloadAfter <= TimeSpan.Zero)
        {
            return;
        }

        lock (_modelLock)
        {
            CancelUnloadTimer();
            if (!_disposed && _factory is not null)
            {
                _unloadTimer = new Timer(static state => ((WhisperSpeechTranscriber)state!).UnloadModel(), this, _unloadAfter, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void UnloadModel()
    {
        lock (_modelLock)
        {
            if (_activeModelUses == 0)
            {
                DisposeLoadedFactoryNoTimerCancel();
            }
        }
    }

    private void DisposeLoadedFactoryNoTimerCancel()
    {
        CancelUnloadTimer();
        _factory?.Dispose();
        _factory = null;
        _factoryPath = null;
    }

    private void CancelUnloadTimer()
    {
        _unloadTimer?.Dispose();
        _unloadTimer = null;
    }

    private static string NormalizeTranscript(string text)
    {
        var chars = text.Where(character => !char.IsControl(character) || char.IsWhiteSpace(character)).ToArray();
        return string.Join(' ', new string(chars).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static string SanitizeError(Exception exception)
    {
        var message = exception.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return message.Length <= 180 ? message : message[..180] + "…";
    }
}
