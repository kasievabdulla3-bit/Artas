namespace Artas.Core.Audio;

public sealed record SpeechModelDownloadSnapshot(
    SpeechModelDownloadStatus Status,
    string ModelId,
    string ModelName,
    long DownloadedBytes,
    long TotalBytes,
    string Message);
