namespace Artas.Core.Tasks;

public sealed record PersistedQueuedCommand(Guid Id, string Command, string TrustedRootPath, DateTimeOffset EnqueuedAtUtc);
