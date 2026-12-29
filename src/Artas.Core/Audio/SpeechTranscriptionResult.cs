namespace Artas.Core.Audio;

public sealed record SpeechTranscriptionResult(SpeechTranscriptionStatus Status, string Text, string? Error = null, string? Backend = null);
