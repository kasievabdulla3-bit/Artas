namespace Artas.Core.Audio;

public sealed record VoiceInputCapability(
    bool Available,
    string? CaptureBackend,
    string? TranscriptionBackend,
    bool ModelReady,
    string? ModelName,
    string? UnavailableReason)
{
    public bool Enabled { get; init; } = true;
}
