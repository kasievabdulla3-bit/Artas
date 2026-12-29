namespace Artas.Automation.Contracts;

public sealed record WindowElementInfo(
    string Name,
    string Role,
    bool Enabled,
    bool Offscreen,
    bool StateKnown,
    bool GeometryKnown,
    int X,
    int Y,
    int Width,
    int Height,
    AccessibilityObjectReference Reference,
    string? Value = null);
