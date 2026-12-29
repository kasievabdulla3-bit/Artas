namespace Artas.Automation.Contracts;

public sealed record WindowInfo(
    string Id,
    int Desktop,
    string Host,
    string Title,
    bool IsActive,
    int? ProcessId = null,
    string? ProcessName = null);
