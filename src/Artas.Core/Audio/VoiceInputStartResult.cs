namespace Artas.Core.Audio;

public sealed record VoiceInputStartResult(bool Started, string Message, string? CaptureBackend = null);
