namespace Artas.Core.Audio;

public enum VoiceInputResultStatus
{
    Transcribed,
    Empty,
    TooShort,
    TooLong,
    Unavailable,
    Blocked,
    Failed,
    Cancelled,
    Skipped,
}
