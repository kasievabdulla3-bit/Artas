namespace Artas.Core.Audio;

public interface ISpeechRecognitionModelStore : IDisposable
{
    event EventHandler<SpeechModelDownloadSnapshot>? StateChanged;

    SpeechModelDownloadSnapshot Snapshot { get; }

    SpeechRecognitionModelArtifact Artifact { get; }

    bool TryGetReadyModelPath(out string path, out string? validationError);

    bool EnsureStarted(bool userInitiated = false);

    void Cancel();
}
