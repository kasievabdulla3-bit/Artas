namespace Artas.Core.Audio;

public sealed record SpeechCapability(bool Available, string? Backend, string? UnavailableReason)
{
    public bool Enabled { get; init; } = true;
}
