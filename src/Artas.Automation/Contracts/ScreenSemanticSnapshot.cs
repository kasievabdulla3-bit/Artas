namespace Artas.Automation.Contracts;

public sealed record ScreenSemanticSnapshot(
    bool Available,
    string? WindowTitle,
    string? Diagnostic,
    IReadOnlyList<ScreenSemanticElement> Elements,
    int ScannedElementCount,
    bool ScanTruncated,
    bool UsedLastExternalWindow,
    bool UsedStackingFallback = false);
