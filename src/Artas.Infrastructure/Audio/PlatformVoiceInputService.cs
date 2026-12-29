using Artas.Core.Audio;

namespace Artas.Infrastructure.Audio;

public sealed class PlatformVoiceInputService : IVoiceInputService, IVoiceInputCapabilityInvalidation
{
    private static readonly TimeSpan MinimumSpeechDuration = TimeSpan.FromMilliseconds(350);
    private readonly IMicrophoneCaptureBackend[] _captureBackends;
    private readonly ISpeechTranscriber _transcriber;
    private readonly Func<TimeSpan, TimeSpan> _transcriptionTimeoutSelector;
    private volatile bool _autoStopEnabled;
    private readonly object _sync = new();
    private volatile bool _enabled;
    private VoiceInputPhase _phase = VoiceInputPhase.Idle;
    private IMicrophoneCaptureSession? _session;
    private VoiceEndpointDetector? _endpointDetector;
    private CancellationTokenSource? _transcriptionCancellation;
    private string? _activeCaptureBackend;
    private double _inputLevel;
    private bool _autoStopRaised;
    private int _activeGeneration;
    private readonly object _capabilitySync = new();
    private VoiceInputCapability? _capabilityCache;
    private DateTimeOffset _capabilityCacheUtc;
    private volatile bool _disposed;
    private long _lastLevelStatePublishUtcTicks;

    public PlatformVoiceInputService(
        IEnumerable<IMicrophoneCaptureBackend> captureBackends,
        ISpeechTranscriber transcriber,
        bool enabled = true,
        bool autoStopEnabled = true)
        : this(captureBackends, transcriber, enabled, autoStopEnabled, null)
    {
    }

    internal PlatformVoiceInputService(
        IEnumerable<IMicrophoneCaptureBackend> captureBackends,
        ISpeechTranscriber transcriber,
        bool enabled,
        bool autoStopEnabled,
        Func<TimeSpan, TimeSpan>? transcriptionTimeoutSelector)
    {
        _captureBackends = (captureBackends ?? throw new ArgumentNullException(nameof(captureBackends))).ToArray();
        if (_captureBackends.Length == 0)
        {
            throw new ArgumentException("At least one microphone capture backend is required.", nameof(captureBackends));
        }

        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _transcriptionTimeoutSelector = transcriptionTimeoutSelector ?? DefaultTranscriptionTimeout;
        _enabled = enabled;
        _autoStopEnabled = autoStopEnabled;
        if (!enabled)
        {
            _phase = VoiceInputPhase.Disabled;
        }
    }

    public event EventHandler? StateChanged;

    public event EventHandler? AutoStopRequested;

    public VoiceInputPhase Phase => !_enabled && _phase is VoiceInputPhase.Idle ? VoiceInputPhase.Disabled : _phase;

    public bool IsEnabled => _enabled;

    public bool AutoStopEnabled => _autoStopEnabled;

    public bool HasVoiceActivity => Phase is VoiceInputPhase.Recording or VoiceInputPhase.Transcribing;

    public double InputLevel => Volatile.Read(ref _inputLevel);

    public string ConfiguredInputDeviceName => _captureBackends.FirstOrDefault(backend => backend.ConfiguredDeviceName.Length != 0)?.ConfiguredDeviceName ?? string.Empty;

    public void SetEnabled(bool enabled)
    {
        InvalidateCapabilityCache();
        var changed = _enabled != enabled;
        _enabled = enabled;
        if (!enabled)
        {
            Cancel();
        }
        else
        {
            lock (_sync)
            {
                if (_phase == VoiceInputPhase.Disabled)
                {
                    _phase = VoiceInputPhase.Idle;
                }
            }
        }

        if (changed)
        {
            PublishState();
        }
    }

    public void SetAutoStopEnabled(bool enabled)
    {
        _autoStopEnabled = enabled;
        PublishState();
    }

    public VoiceInputCapability GetCapability()
    {
        lock (_capabilitySync)
        {
            if (_capabilityCache is not null && DateTimeOffset.UtcNow - _capabilityCacheUtc < TimeSpan.FromMilliseconds(500))
            {
                return _capabilityCache;
            }
        }

        var transcriptionAvailable = _transcriber.IsAvailable(out var transcriptionError);
        var modelReady = _transcriber.ModelReady;
        IMicrophoneCaptureBackend? captureBackend = null;
        string? captureError = null;
        foreach (var candidate in _captureBackends)
        {
            if (candidate.IsAvailable(out var candidateError))
            {
                captureBackend = candidate;
                break;
            }

            captureError ??= candidateError;
        }

        var available = _enabled && captureBackend is not null && transcriptionAvailable;
        var reason = !_enabled
            ? "голосовой ввод выключен в настройках"
            : captureBackend is null
                ? captureError ?? "supported microphone capture backend не найден"
                : transcriptionAvailable
                    ? null
                    : transcriptionError;
        var capability = new VoiceInputCapability(
            available,
            captureBackend?.Name,
            transcriptionAvailable ? _transcriber.Name : null,
            modelReady,
            _transcriber.ModelName,
            reason)
        {
            Enabled = _enabled,
        };
        lock (_capabilitySync)
        {
            _capabilityCache = capability;
            _capabilityCacheUtc = DateTimeOffset.UtcNow;
        }

        return capability;
    }

    private void InvalidateCapabilityCache()
    {
        lock (_capabilitySync)
        {
            _capabilityCache = null;
            _capabilityCacheUtc = default;
        }
    }

    public void InvalidateCapability() => InvalidateCapabilityCache();

    public IReadOnlyList<AudioInputDeviceInfo> ListInputDevices()
    {
        foreach (var backend in _captureBackends)
        {
            try
            {
                var devices = backend.ListInputDevices();
                if (devices.Count != 0)
                {
                    return devices;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
            }
        }

        return [];
    }

    public bool TrySetInputDevice(string deviceName, out string? errorMessage)
    {
        var normalized = (deviceName ?? string.Empty).Trim();
        if (normalized.Length > 240)
        {
            errorMessage = "имя microphone input device слишком длинное";
            return false;
        }

        if (HasVoiceActivity)
        {
            errorMessage = "нельзя менять микрофон во время записи или распознавания";
            return false;
        }

        var devices = ListInputDevices();
        if (devices.Count == 0)
        {
            errorMessage = "microphone input devices сейчас недоступны для проверки";
            return false;
        }

        if (normalized.Length != 0)
        {
            var selected = devices.FirstOrDefault(device => string.Equals(device.Name, normalized, StringComparison.Ordinal));
            if (selected is null)
            {
                errorMessage = "выбранный микрофон не найден среди текущих input devices";
                return false;
            }

            if (selected.IsMonitor)
            {
                errorMessage = "выбранный source является monitor выхода, а не микрофоном";
                return false;
            }
        }

        foreach (var backend in _captureBackends)
        {
            backend.SetConfiguredDeviceName(normalized);
        }

        errorMessage = null;
        InvalidateCapabilityCache();
        PublishState();
        return true;
    }

    public async Task<VoiceInputStartResult> StartCaptureAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_enabled)
        {
            return new VoiceInputStartResult(false, "Голосовой ввод выключен; запись не начата.");
        }

        lock (_sync)
        {
            if (_phase != VoiceInputPhase.Idle)
            {
                return new VoiceInputStartResult(false, "Голосовой ввод уже активен; повторный запуск пропущен.");
            }
        }

        return await Task.Run(() => StartCaptureCoreAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<VoiceInputStartResult> StartCaptureCoreAsync(CancellationToken cancellationToken)
    {
        if (!_transcriber.IsAvailable(out _))
        {
            await _transcriber.PrepareAsync(cancellationToken).ConfigureAwait(false);
        }

        var capability = GetCapability();
        if (!capability.Available || capability.CaptureBackend is null)
        {
            var preparation = _transcriber.PreparationInProgress
                ? " Локальная voice-модель сейчас загружается и проверяется; запись начнётся после повторного нажатия, когда она будет готова."
                : string.Empty;
            return new VoiceInputStartResult(false, "Голосовой ввод недоступен: " + (capability.UnavailableReason ?? "нет supported backend") + preparation);
        }

        var backend = _captureBackends.First(candidate => candidate.Name == capability.CaptureBackend);
        IMicrophoneCaptureSession session;
        try
        {
            session = await backend.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new VoiceInputStartResult(false, "Не удалось начать запись микрофона: " + Sanitize(ex.Message));
        }

        lock (_sync)
        {
            if (_phase != VoiceInputPhase.Idle || !_enabled)
            {
                session.Dispose();
                return new VoiceInputStartResult(false, "Голосовой ввод изменил состояние до старта; запись отменена.");
            }

            _session = session;
            _endpointDetector = new VoiceEndpointDetector();
            _activeCaptureBackend = backend.Name;
            Volatile.Write(ref _inputLevel, 0);
            _autoStopRaised = false;
            Interlocked.Exchange(ref _lastLevelStatePublishUtcTicks, 0);
            _activeGeneration++;
            _phase = VoiceInputPhase.Recording;
        }

        session.LevelChanged += OnCaptureLevelChanged;
        PublishState();
        return new VoiceInputStartResult(true, "Слушаю локально. Отпустите клавишу или дождитесь паузы; аудио не сохраняется и не отправляется в сеть.", backend.Name);
    }

    public async Task<VoiceInputResult> StopAndTranscribeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IMicrophoneCaptureSession? session;
        string? captureBackend;
        int generation;
        lock (_sync)
        {
            session = _session;
            captureBackend = _activeCaptureBackend;
            generation = _activeGeneration;
            if (session is null || _phase != VoiceInputPhase.Recording)
            {
                return new VoiceInputResult(VoiceInputResultStatus.Skipped, "Нет активной записи микрофона.");
            }

            _session = null;
            _phase = VoiceInputPhase.Transcribing;
            Volatile.Write(ref _inputLevel, 0);
        }

        session.LevelChanged -= OnCaptureLevelChanged;
        PublishState();
        CapturedAudio audio;
        try
        {
            audio = await session.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            session.Dispose();
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.Cancelled, "Запись голоса отменена до распознавания.", Backend: captureBackend);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            session.Dispose();
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.Failed, "Не удалось завершить запись микрофона: " + Sanitize(ex.Message), Backend: captureBackend);
        }

        session.Dispose();
        if (audio.CaptureError is not null)
        {
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.Failed, "Микрофонный backend завершился с ошибкой: " + Sanitize(audio.CaptureError), Backend: captureBackend, Duration: audio.Duration);
        }

        if (audio.Truncated || audio.Duration.TotalSeconds >= VoiceEndpointDetector.MaxCaptureSeconds)
        {
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.TooLong, "Слишком длинная голосовая команда: максимум 120 секунд. Частичное аудио отброшено, ничего не выполнено.", Backend: captureBackend, Duration: audio.Duration);
        }

        if (audio.Duration < MinimumSpeechDuration || audio.Samples.Length == 0)
        {
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.TooShort, "Слишком короткое нажатие голосового ввода; запись отброшена.", Backend: captureBackend, Duration: audio.Duration);
        }

        if (!VoiceAudioPreparer.HasSpeechLikeActivity(audio.Samples, audio.SampleRate))
        {
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.Empty, "В записи не обнаружена речь с характерной динамикой; распознавание не запускалось, ничего не выполнено.", Backend: captureBackend, Duration: audio.Duration);
        }

        bool cancelledBeforeTranscription;
        lock (_sync)
        {
            cancelledBeforeTranscription = generation != _activeGeneration;
        }

        if (cancelledBeforeTranscription)
        {
            FinishToIdle();
            return new VoiceInputResult(VoiceInputResultStatus.Cancelled, "Запись голоса отменена до распознавания; ничего не выполнено.", Backend: captureBackend, Duration: audio.Duration);
        }

        CancellationTokenSource linkedCancellation;
        lock (_sync)
        {
            _transcriptionCancellation?.Dispose();
            _transcriptionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCancellation = _transcriptionCancellation;
        }

        SpeechTranscriptionResult transcription;
        var transcriptionTimedOut = false;
        var transcriptionAbandoned = false;
        var transcriptionTask = Task.Run(
            () => _transcriber.TranscribeAsync(audio.Samples, audio.SampleRate, linkedCancellation.Token),
            linkedCancellation.Token);
        try
        {
            transcription = await transcriptionTask.WaitAsync(_transcriptionTimeoutSelector(audio.Duration), linkedCancellation.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            transcriptionTimedOut = true;
            transcriptionAbandoned = AbandonTranscriptionIfRunning(transcriptionTask, linkedCancellation);
            transcription = new SpeechTranscriptionResult(SpeechTranscriptionStatus.Failed, string.Empty, "превышен безопасный лимит локального распознавания; результат отброшен", _transcriber.Name);
        }
        catch (OperationCanceledException) when (linkedCancellation.IsCancellationRequested)
        {
            transcriptionAbandoned = AbandonTranscriptionIfRunning(transcriptionTask, linkedCancellation);
            transcription = new SpeechTranscriptionResult(SpeechTranscriptionStatus.Cancelled, string.Empty, Backend: _transcriber.Name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ObjectDisposedException or DllNotFoundException)
        {
            transcription = new SpeechTranscriptionResult(SpeechTranscriptionStatus.Failed, string.Empty, Sanitize(ex.Message), _transcriber.Name);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_transcriptionCancellation, linkedCancellation))
                {
                    _transcriptionCancellation = null;
                }
            }

            if (!transcriptionAbandoned)
            {
                linkedCancellation.Dispose();
            }
        }

        var cancelledByUser = false;
        lock (_sync)
        {
            cancelledByUser = generation != _activeGeneration;
        }

        FinishToIdle();
        if (cancelledByUser)
        {
            return new VoiceInputResult(VoiceInputResultStatus.Cancelled, "Распознавание голоса отменено; результат отброшен, ничего не выполнено.", Backend: transcription.Backend ?? captureBackend, Duration: audio.Duration);
        }

        if (transcriptionTimedOut)
        {
            return new VoiceInputResult(VoiceInputResultStatus.Failed, "Локальное распознавание превысило безопасный лимит времени; результат отброшен, ничего не выполнено.", Backend: transcription.Backend ?? captureBackend, Duration: audio.Duration);
        }

        return transcription.Status switch
        {
            SpeechTranscriptionStatus.Transcribed => new VoiceInputResult(VoiceInputResultStatus.Transcribed, "Голос распознан локально.", transcription.Text, transcription.Backend ?? captureBackend, audio.Duration),
            SpeechTranscriptionStatus.Empty => new VoiceInputResult(VoiceInputResultStatus.Empty, string.IsNullOrWhiteSpace(transcription.Error) ? "Речь не распознана; ничего не выполнено." : "Речь не распознана как исполняемая команда (" + transcription.Error + "); ничего не выполнено.", Backend: transcription.Backend ?? captureBackend, Duration: audio.Duration),
            SpeechTranscriptionStatus.Unavailable => new VoiceInputResult(VoiceInputResultStatus.Unavailable, "Локальное распознавание недоступно: " + (transcription.Error ?? "unknown"), Backend: transcription.Backend ?? captureBackend, Duration: audio.Duration),
            SpeechTranscriptionStatus.Cancelled => new VoiceInputResult(VoiceInputResultStatus.Cancelled, "Распознавание голоса отменено; ничего не выполнено.", Backend: transcription.Backend ?? captureBackend, Duration: audio.Duration),
            _ => new VoiceInputResult(VoiceInputResultStatus.Failed, "Ошибка локального распознавания: " + (transcription.Error ?? "unknown"), Backend: transcription.Backend ?? captureBackend, Duration: audio.Duration),
        };
    }

    internal static TimeSpan DefaultTranscriptionTimeout(TimeSpan audioDuration)
    {
        var seconds = Math.Clamp((audioDuration.TotalSeconds * 2) + 15, 30, 180);
        return TimeSpan.FromSeconds(seconds);
    }

    private static bool AbandonTranscriptionIfRunning(Task<SpeechTranscriptionResult> transcriptionTask, CancellationTokenSource linkedCancellation)
    {
        if (transcriptionTask.IsCompleted)
        {
            return false;
        }

        try
        {
            linkedCancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _ = transcriptionTask.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
                linkedCancellation.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return true;
    }

    public void Cancel()
    {
        IMicrophoneCaptureSession? session;
        CancellationTokenSource? transcriptionCancellation;
        lock (_sync)
        {
            session = _session;
            transcriptionCancellation = _transcriptionCancellation;
            _session = null;
            _endpointDetector = null;
            _activeCaptureBackend = null;
            Volatile.Write(ref _inputLevel, 0);
            _activeGeneration++;
            if (_phase == VoiceInputPhase.Recording)
            {
                _phase = _enabled ? VoiceInputPhase.Idle : VoiceInputPhase.Disabled;
            }
        }

        session?.Cancel();
        transcriptionCancellation?.Cancel();
        PublishState();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
        _transcriber.Dispose();
    }

    private void OnCaptureLevelChanged(object? sender, VoiceInputLevelEventArgs args)
    {
        var shouldRequestStop = false;
        lock (_sync)
        {
            if (_phase != VoiceInputPhase.Recording || _session is null || !ReferenceEquals(sender, _session))
            {
                return;
            }

            Volatile.Write(ref _inputLevel, args.NormalizedLevel);
            if (!_autoStopRaised && _endpointDetector is not null)
            {
                shouldRequestStop = _endpointDetector.Update(args.RootMeanSquare, _session.Duration.TotalSeconds, _autoStopEnabled);
                if (shouldRequestStop)
                {
                    _autoStopRaised = true;
                }
            }
        }

        var publishLevelState = shouldRequestStop;
        var nowTicks = DateTime.UtcNow.Ticks;
        if (!publishLevelState && nowTicks - Interlocked.Read(ref _lastLevelStatePublishUtcTicks) >= TimeSpan.TicksPerSecond / 10)
        {
            publishLevelState = true;
        }

        if (publishLevelState)
        {
            Interlocked.Exchange(ref _lastLevelStatePublishUtcTicks, nowTicks);
            PublishState();
        }

        if (shouldRequestStop)
        {
            AutoStopRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void FinishToIdle()
    {
        lock (_sync)
        {
            _endpointDetector = null;
            _activeCaptureBackend = null;
            Volatile.Write(ref _inputLevel, 0);
            if (_phase == VoiceInputPhase.Transcribing)
            {
                _phase = _enabled ? VoiceInputPhase.Idle : VoiceInputPhase.Disabled;
            }
        }

        PublishState();
    }

    private void PublishState() => StateChanged?.Invoke(this, EventArgs.Empty);

    private static string Sanitize(string value)
    {
        var text = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= 180 ? text : text[..180] + "…";
    }
}
