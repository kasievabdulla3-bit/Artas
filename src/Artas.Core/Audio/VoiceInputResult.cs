namespace Artas.Core.Audio;

public sealed record VoiceInputResult(
    VoiceInputResultStatus Status,
    string Message,
    string? Text = null,
    string? Backend = null,
    TimeSpan Duration = default);
