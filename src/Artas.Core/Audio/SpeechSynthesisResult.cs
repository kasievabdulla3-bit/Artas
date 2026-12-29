namespace Artas.Core.Audio;

public sealed record SpeechSynthesisResult(SpeechSynthesisStatus Status, string Message, string? Backend = null)
{
    public bool SafetySubstituted { get; init; }
}
