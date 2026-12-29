namespace Artas.Automation.Contracts;

public sealed record AccessibilityActionResolution(
    AccessibilityActionResolutionStatus Status,
    AccessibilityActionInfo? Action = null,
    string? Diagnostic = null);
