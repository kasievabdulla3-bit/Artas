namespace Artas.Core.Audio;

public interface ISpeechTranscriber : IDisposable
{
    string Name { get; }

    string ModelName { get; }

    bool PreparationInProgress { get; }

    bool ModelReady { get; }

    bool IsAvailable(out string? unavailableReason);

    Task PrepareAsync(CancellationToken cancellationToken);

    Task<SpeechTranscriptionResult> TranscribeAsync(float[] samples, int sampleRate, CancellationToken cancellationToken);
}
