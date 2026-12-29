namespace Artas.Execution.Models;

public enum ModelDownloadStatus
{
    Idle,
    Running,
    Done,
    Error,
}

public sealed record ModelDownloadSnapshot(
    ModelDownloadStatus Status,
    string ModelId,
    string ModelName,
    long DownloadedBytes,
    long TotalBytes,
    string Message);
