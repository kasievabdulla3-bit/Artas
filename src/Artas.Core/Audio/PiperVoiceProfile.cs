namespace Artas.Core.Audio;

public sealed record PiperVoiceProfile(
    string Id,
    string DisplayName,
    string ModelPath,
    long SizeBytes,
    DateTimeOffset AddedUtc);
