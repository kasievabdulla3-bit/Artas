namespace Artas.Core.Audio;

public interface ISpeechSynthesisBackend
{
    string Name { get; }

    bool IsAvailable(out string? unavailableReason);

    Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken);
}
