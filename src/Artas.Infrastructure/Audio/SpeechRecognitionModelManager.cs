using Artas.Core.Audio;
using Artas.Core.Hardware;

namespace Artas.Infrastructure.Audio;

public sealed class SpeechRecognitionModelManager : ISpeechRecognitionModelStore, ISpeechTranscriber, ISpeechRecognitionModelSelection
{
    private readonly HttpClient _httpClient;
    private readonly string _modelsDirectory;
    private readonly string _device;
    private readonly TimeSpan _unloadAfter;
    private readonly bool _modelDownloadAllowed;
    private readonly AdaptiveHardwareProfile _hardwareProfile;
    private readonly object _sync = new();
    private readonly Dictionary<string, SpeechRecognitionModelStore> _stores = new(StringComparer.Ordinal);
    private Bundle _current;
    private string _requestedModelKey;
    private int _activeTranscriptions;
    private bool _disposed;

    public SpeechRecognitionModelManager(
        HttpClient httpClient,
        string modelsDirectory,
        string requestedModelKey,
        AdaptiveHardwareProfile hardwareProfile,
        string device = "cpu",
        TimeSpan? unloadAfter = null,
        bool modelDownloadAllowed = true)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (string.IsNullOrWhiteSpace(modelsDirectory))
        {
            throw new ArgumentException("Speech model directory is required.", nameof(modelsDirectory));
        }

        if (!IsValidRequestedKey(requestedModelKey))
        {
            throw new ArgumentException("Speech model key must be auto, tiny, base or small.", nameof(requestedModelKey));
        }

        _modelsDirectory = modelsDirectory;
        _requestedModelKey = NormalizeKey(requestedModelKey);
        _hardwareProfile = hardwareProfile ?? throw new ArgumentNullException(nameof(hardwareProfile));
        _device = string.IsNullOrWhiteSpace(device) ? "cpu" : device.Trim().ToLowerInvariant();
        _unloadAfter = unloadAfter ?? TimeSpan.FromSeconds(180);
        _modelDownloadAllowed = modelDownloadAllowed;
        _current = CreateBundle(ResolveArtifact(_requestedModelKey));
        Attach(_current);
    }

    public event EventHandler<SpeechModelDownloadSnapshot>? StateChanged;

    public event EventHandler? SelectionChanged;

    public SpeechModelDownloadSnapshot Snapshot => Current.Store.Snapshot;

    public SpeechRecognitionModelArtifact Artifact => Current.Store.Artifact;

    public string Name => Current.Transcriber.Name;

    public string ModelName => Current.Transcriber.ModelName;

    public bool PreparationInProgress => Current.Transcriber.PreparationInProgress;

    public bool ModelReady => Current.Transcriber.ModelReady;

    public string RequestedModelKey
    {
        get
        {
            lock (_sync)
            {
                return _requestedModelKey;
            }
        }
    }

    public string EffectiveModelKey => Current.Store.Artifact.Key;

    private Bundle Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public bool TrySetModel(string key, out string? errorMessage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsValidRequestedKey(key))
        {
            errorMessage = "voice-модель должна быть auto, tiny, base или small";
            return false;
        }

        Bundle? previous = null;
        Bundle createdOrCurrent;
        var normalized = NormalizeKey(key);
        lock (_sync)
        {
            if (string.Equals(_requestedModelKey, normalized, StringComparison.Ordinal))
            {
                errorMessage = null;
                return true;
            }

            if (_activeTranscriptions != 0)
            {
                errorMessage = "нельзя менять voice-модель во время активного распознавания";
                return false;
            }

            var artifact = ResolveArtifact(normalized);
            if (string.Equals(_current.Store.Artifact.Key, artifact.Key, StringComparison.Ordinal))
            {
                _requestedModelKey = normalized;
                createdOrCurrent = _current;
            }
            else
            {
                createdOrCurrent = CreateBundle(artifact);
                previous = _current;
                Detach(previous);
                _current = createdOrCurrent;
                Attach(createdOrCurrent);
                _requestedModelKey = normalized;
            }
        }

        if (previous is not null)
        {
            previous.Store.Cancel();
            previous.Transcriber.Dispose();
        }

        errorMessage = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, createdOrCurrent.Store.Snapshot);
        return true;
    }

    public bool TryGetReadyModelPath(out string path, out string? validationError) => Current.Store.TryGetReadyModelPath(out path, out validationError);

    public bool EnsureStarted(bool userInitiated = false) => Current.Store.EnsureStarted(userInitiated);

    public void Cancel() => Current.Store.Cancel();

    public bool IsAvailable(out string? unavailableReason) => Current.Transcriber.IsAvailable(out unavailableReason);

    public Task PrepareAsync(CancellationToken cancellationToken) => Current.Transcriber.PrepareAsync(cancellationToken);

    public async Task<SpeechTranscriptionResult> TranscribeAsync(float[] samples, int sampleRate, CancellationToken cancellationToken)
    {
        Bundle bundle;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeTranscriptions++;
            bundle = _current;
        }

        try
        {
            return await bundle.Transcriber.TranscribeAsync(samples, sampleRate, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _activeTranscriptions--;
            }
        }
    }

    public void Dispose()
    {
        Bundle bundle;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            bundle = _current;
            Detach(bundle);
        }

        bundle.Transcriber.Dispose();
        foreach (var store in _stores.Values)
        {
            store.Cancel();
            store.Dispose();
        }
    }

    private Bundle CreateBundle(SpeechRecognitionModelArtifact artifact)
    {
        if (!_stores.TryGetValue(artifact.Key, out var store))
        {
            store = new SpeechRecognitionModelStore(_httpClient, _modelsDirectory, artifact);
            _stores.Add(artifact.Key, store);
        }

        var transcriber = new WhisperSpeechTranscriber(store, _device, _unloadAfter, _modelDownloadAllowed);
        return new Bundle(store, transcriber);
    }

    private SpeechRecognitionModelArtifact ResolveArtifact(string requestedKey)
    {
        if (SpeechRecognitionModelCatalog.TryGetConcrete(requestedKey, out var concrete))
        {
            return concrete;
        }

        return string.Equals(_hardwareProfile.Tier, "lite", StringComparison.Ordinal)
            ? SpeechRecognitionModelCatalog.Tiny
            : SpeechRecognitionModelCatalog.Base;
    }

    private void Attach(Bundle bundle) => bundle.Store.StateChanged += ForwardStoreState;

    private void Detach(Bundle bundle) => bundle.Store.StateChanged -= ForwardStoreState;

    private void ForwardStoreState(object? sender, SpeechModelDownloadSnapshot snapshot)
    {
        if (sender is SpeechRecognitionModelStore store && ReferenceEquals(store, Current.Store))
        {
            StateChanged?.Invoke(this, snapshot);
        }
    }

    private static string NormalizeKey(string key) => key.Trim().ToLowerInvariant();

    private static bool IsValidRequestedKey(string? key) =>
        key is not null && NormalizeKey(key) is "auto" or "tiny" or "base" or "small";

    private sealed class Bundle(SpeechRecognitionModelStore store, WhisperSpeechTranscriber transcriber)
    {
        public SpeechRecognitionModelStore Store { get; } = store;

        public WhisperSpeechTranscriber Transcriber { get; } = transcriber;
    }
}
