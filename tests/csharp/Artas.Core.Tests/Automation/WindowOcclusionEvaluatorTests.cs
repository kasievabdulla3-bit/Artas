using Artas.Automation;
using Artas.Automation.Contracts;
using Xunit;

namespace Artas.Core.Tests.Automation;

public sealed class WindowOcclusionEvaluatorTests
{
    private static readonly WindowInfo Target = new("0x100", 0, "host", "Target", true);

    [Fact]
    public void UpperWindowCoveringPointOccludesIt()
    {
        var upper = new WindowInfo("0x200", 0, "host", "Overlay", false);
        var result = Evaluate(upper, new WindowGeometry(90, 90, 30, 30), ["0x100", "0x200"], 100, 100, 100, 100);

        Assert.False(result.IsVisible);
        Assert.Contains("Overlay", result.BlockingWindowEvidence);
    }

    [Fact]
    public void LowerOrOtherDesktopWindowsDoNotOccludePoint()
    {
        var lower = new WindowInfo("0x200", 0, "host", "Lower", false);
        var otherDesktop = new WindowInfo("0x300", 1, "host", "Other", false);
        var windows = new[] { Target, lower, otherDesktop };
        var geometries = new Dictionary<string, WindowGeometry>
        {
            ["0x200"] = new(90, 90, 30, 30),
            ["0x300"] = new(90, 90, 30, 30),
        };
        var result = WindowOcclusionEvaluator.Evaluate(Target, windows, geometries, ["0x200", "0x100", "0x300"], 100, 100, 100, 100);

        Assert.True(result.IsAvailable);
        Assert.True(result.IsVisible);
    }

    [Fact]
    public void StickyUpperWindowIsConsideredOnEveryDesktop()
    {
        var upper = new WindowInfo("0x200", -1, "host", "Panel", false);
        var result = Evaluate(upper, new WindowGeometry(90, 90, 30, 30), ["0x100", "0x200"], 100, 100, 100, 100);

        Assert.False(result.IsVisible);
    }

    [Fact]
    public void DragSegmentCrossingUpperWindowIsOccludedEvenWhenEndpointsAreVisible()
    {
        var upper = new WindowInfo("0x200", 0, "host", "Overlay", false);
        var result = Evaluate(upper, new WindowGeometry(190, 190, 20, 20), ["0x100", "0x200"], 100, 100, 300, 300);

        Assert.False(result.IsVisible);
    }

    [Fact]
    public void DragSegmentMissingUpperWindowRemainsVisible()
    {
        var upper = new WindowInfo("0x200", 0, "host", "Overlay", false);
        var result = Evaluate(upper, new WindowGeometry(221, 190, 20, 20), ["0x100", "0x200"], 100, 100, 300, 300);

        Assert.True(result.IsVisible);
    }

    [Fact]
    public void MissingStackingTargetOrGeometryIsUnavailable()
    {
        var upper = new WindowInfo("0x200", 0, "host", "Overlay", false);
        var missingTarget = WindowOcclusionEvaluator.Evaluate(Target, [Target, upper], new Dictionary<string, WindowGeometry>(), ["0x200"], 100, 100, 100, 100);
        var missingGeometry = WindowOcclusionEvaluator.Evaluate(Target, [Target, upper], new Dictionary<string, WindowGeometry>(), ["0x100", "0x200"], 100, 100, 100, 100);

        Assert.False(missingTarget.IsAvailable);
        Assert.False(missingGeometry.IsAvailable);
    }

    [Fact]
    public void ZeroSizedUnmappedUpperWindowDoesNotOcclude()
    {
        var upper = new WindowInfo("0x200", 0, "host", "Minimized", false);
        var result = Evaluate(upper, new WindowGeometry(0, 0, 0, 0), ["0x100", "0x200"], 100, 100, 100, 100);

        Assert.True(result.IsVisible);
    }

    private static WindowOcclusionResult Evaluate(WindowInfo upper, WindowGeometry geometry, IReadOnlyList<string> stacking, int startX, int startY, int endX, int endY) =>
        WindowOcclusionEvaluator.Evaluate(Target, [Target, upper], new Dictionary<string, WindowGeometry> { [upper.Id] = geometry }, stacking, startX, startY, endX, endY);
}
