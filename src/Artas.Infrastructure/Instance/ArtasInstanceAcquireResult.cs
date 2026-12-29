namespace Artas.Infrastructure.Instance;

public sealed record ArtasInstanceAcquireResult(ArtasInstanceAcquireStatus Status, ArtasInstanceGuard? Guard, string? ErrorMessage);
