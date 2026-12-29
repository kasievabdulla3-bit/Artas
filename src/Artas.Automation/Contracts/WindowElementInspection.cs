namespace Artas.Automation.Contracts;

public sealed record WindowElementInspection(
    WindowElementInspectionStatus Status,
    IReadOnlyList<WindowElementInfo> Elements,
    bool ScanTruncated,
    string? Diagnostic = null);
