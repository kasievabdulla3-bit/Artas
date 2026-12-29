namespace Artas.Core.SystemStatus;

public sealed record NetworkStatusSnapshot(
    bool NetworkInterfaceAvailable,
    bool? HttpReachable,
    long? LatencyMilliseconds,
    string Detail,
    IReadOnlyList<string>? LocalIPv4Addresses = null,
    string? ExternalIPv4Address = null);
