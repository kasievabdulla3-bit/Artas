namespace Artas.Perception.Contracts;

public sealed record VisualChangeComparison(
    bool IsAvailable,
    bool DimensionsMatch,
    int Width,
    int Height,
    int DifferentPixels,
    double ChangedPixelRatio,
    double MeanAbsoluteChannelDelta,
    string? Diagnostic)
{
    public bool HasObservedChange => IsAvailable && (!DimensionsMatch || DifferentPixels > 0);
}
