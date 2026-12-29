using Artas.Core.Audio;

namespace Artas.Infrastructure.Audio;

public sealed class PlatformTextToSpeechService : ITextToSpeechService, IPiperSpeechConfigurator
{
    private const int MaxPendingSpeeches = 5;
    private IReadOnlyList<ISpeechSynthesisBackend> _backends;
    private volatile bool _enabled;
    private int _defaultRate;
    private readonly SemaphoreSlim _serialization = new(1, 1);
    private readonly IVoiceSpeechBackendResolver? _voiceResolver;
    private readonly object _activeLock = new();
    private CancellationTokenSource? _activeSpeech;
    private int _pendingSpeeches;
    private long _generation;

    public PlatformTextToSpeechService(bool initiallyEnabled = true, int initialRate = 0, string? piperExecutablePath = null, string? piperModelPath = null, IVoiceSpeechBackendResolver? voiceResolver = null)
        : this(CreatePlatformBackends(piperExecutablePath, piperModelPath), initiallyEnabled, initialRate, voiceResolver)
    {
    }

    internal PlatformTextToSpeechService(IReadOnlyList<ISpeechSynthesisBackend> backends, bool initiallyEnabled = true, int initialRate = 0, IVoiceSpeechBackendResolver? voiceResolver = null)
    {
        _backends = backends;
        _enabled = initiallyEnabled;
        _defaultRate = Math.Clamp(initialRate, -10, 10);
        _voiceResolver = voiceResolver;
    }

    public bool IsEnabled => _enabled;

    public int DefaultRate => Volatile.Read(ref _defaultRate);

    public bool HasPendingOrActiveSpeech => Volatile.Read(ref _pendingSpeeches) != 0;

    public void SetEnabled(bool enabled) => _enabled = enabled;

    public void SetDefaultRate(int rate) => Volatile.Write(ref _defaultRate, Math.Clamp(rate, -10, 10));

    public PiperSpeechConfigurationResult ConfigurePiperSpeech(string executablePath, string voiceModelPath)
    {
        var normalizedExecutable = (executablePath ?? string.Empty).Trim();
        var normalizedModel = (voiceModelPath ?? string.Empty).Trim();
        if (normalizedExecutable.Length > 500 || normalizedModel.Length > 500
            || normalizedExecutable.Any(char.IsControl) || normalizedModel.Any(char.IsControl))
        {
            return new PiperSpeechConfigurationResult(false, "Piper executable/model paths must be bounded to 500 characters and contain no control characters.");
        }

        if (normalizedExecutable.Length == 0 && normalizedModel.Length == 0)
        {
            Volatile.Write(ref _backends, CreatePlatformBackends(null, null));
            return new PiperSpeechConfigurationResult(true, "Custom Piper voice disabled; the next speech request uses the normal OS backend when available.");
        }

        if (!OperatingSystem.IsWindows())
        {
            return new PiperSpeechConfigurationResult(false, "Custom Piper voices are currently supported only by the Windows playback backend.");
        }

        var validationError = PiperSpeechBackend.ValidateConfiguredFiles(normalizedExecutable, normalizedModel);
        if (validationError is not null)
        {
            return new PiperSpeechConfigurationResult(false, validationError);
        }

        Volatile.Write(ref _backends, CreatePlatformBackends(normalizedExecutable, normalizedModel));
        return new PiperSpeechConfigurationResult(true, "Custom Piper voice applied without restart; already-active speech finishes with the previous backend.");
    }

    public SpeechCapability GetCapability()
    {
        var selected = _voiceResolver?.Resolve();
        if (selected is not null)
        {
            return selected.IsAvailable(out var selectedReason)
                ? new SpeechCapability(true, selected.Name, null) { Enabled = IsEnabled }
                : new SpeechCapability(false, selected.Name, selectedReason ?? "Selected voice provider is unavailable.") { Enabled = IsEnabled };
        }

        foreach (var backend in Volatile.Read(ref _backends))
        {
            if (backend.IsAvailable(out _))
            {
                return new SpeechCapability(true, backend.Name, null) { Enabled = IsEnabled };
            }
        }

        var reasons = Volatile.Read(ref _backends).Select(backend =>
        {
            backend.IsAvailable(out var reason);
            return backend.Name + ": " + (reason ?? "unavailable");
        }).ToArray();
        return new SpeechCapability(false, null, reasons.Length == 0 ? "No speech backend is configured." : string.Join(" ", reasons)) { Enabled = IsEnabled };
    }

    public async Task<SpeechSynthesisResult> SpeakAsync(string text, int? rate = null, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Blocked, "Speech output is disabled in Artas settings.");
        }

        var preparation = SpeechTextPreparer.Prepare(text);
        if (preparation.Empty)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Blocked, "There is no speakable text after whitespace normalization.");
        }

        var generation = Interlocked.Read(ref _generation);
        if (Interlocked.Increment(ref _pendingSpeeches) > MaxPendingSpeeches)
        {
            Interlocked.Decrement(ref _pendingSpeeches);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Skipped, "Speech request skipped because the bounded speech queue is full.");
        }

        try
        {
            await _serialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Interlocked.Decrement(ref _pendingSpeeches);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech request was cancelled before synthesis started.");
        }

        try
        {
            var selected = _voiceResolver?.Resolve();
            var backend = selected ?? Volatile.Read(ref _backends).FirstOrDefault(candidate => candidate.IsAvailable(out _));
            if (backend is null || (selected is not null && !selected.IsAvailable(out _)))
            {
                var capability = GetCapability();
                return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, capability.UnavailableReason ?? "Speech backend is unavailable.") { SafetySubstituted = preparation.SafetySubstituted };
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_activeLock)
            {
                if (generation != Interlocked.Read(ref _generation))
                {
                    return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech synthesis was interrupted before it started.") { SafetySubstituted = preparation.SafetySubstituted };
                }

                _activeSpeech = linked;
            }

            try
            {
                var result = await backend.SpeakAsync(preparation.Text, rate ?? DefaultRate, linked.Token).ConfigureAwait(false);
                return result with { SafetySubstituted = preparation.SafetySubstituted };
            }
            finally
            {
                lock (_activeLock)
                {
                    if (ReferenceEquals(_activeSpeech, linked))
                    {
                        _activeSpeech = null;
                    }
                }
            }
        }
        finally
        {
            _serialization.Release();
            Interlocked.Decrement(ref _pendingSpeeches);
        }
    }

    public void Dispose()
    {
        Interrupt();
        _serialization.Dispose();
    }

    public void Interrupt()
    {
        lock (_activeLock)
        {
            _generation++;
            try
            {
                _activeSpeech?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static List<ISpeechSynthesisBackend> CreatePlatformBackends(string? piperExecutablePath = null, string? piperModelPath = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var backends = new List<ISpeechSynthesisBackend>();
            if (!string.IsNullOrWhiteSpace(piperExecutablePath) && !string.IsNullOrWhiteSpace(piperModelPath))
            {
                backends.Add(new PiperSpeechBackend(piperExecutablePath, piperModelPath));
            }

            backends.Add(new WindowsPowerShellSpeechBackend());
            return backends;
        }

        return [];
    }
}
