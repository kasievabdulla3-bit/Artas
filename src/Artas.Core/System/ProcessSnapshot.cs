namespace Artas.Core.SystemStatus;

public sealed record ProcessSnapshot(int Id, string Name, long MemoryBytes);
