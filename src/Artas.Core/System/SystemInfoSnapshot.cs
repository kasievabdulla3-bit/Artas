namespace Artas.Core.SystemStatus;

public sealed record SystemInfoSnapshot(
    string OsDescription,
    string Architecture,
    string MachineName,
    int ProcessorCount,
    long? TotalMemoryBytes);
