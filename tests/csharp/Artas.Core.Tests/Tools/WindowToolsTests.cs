using Artas.Automation.Contracts;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class WindowToolsTests
{
    [Fact]
    public void CoordinateSpaceCanonicalEvidenceIsOrderIndependentAndDeduplicated()
    {
        var first = new CoordinateSpace([
            new DisplayMonitorGeometry(0, 0, 1920, 1080),
            new DisplayMonitorGeometry(-1920, 0, 1920, 1080),
        ], "test");
        var second = new CoordinateSpace([
            new DisplayMonitorGeometry(-1920, 0, 1920, 1080),
            new DisplayMonitorGeometry(-1920, 0, 1920, 1080),
            new DisplayMonitorGeometry(0, 0, 1920, 1080),
        ], "test");

        Assert.Equal(first.CanonicalEvidence, second.CanonicalEvidence);
        Assert.Equal(2, second.Monitors.Count);
        Assert.Equal(new DisplayMonitorGeometry(-1920, 0, 1920, 1080), second.FindContaining(-1, 1079));
        Assert.Null(second.FindContaining(-1921, 0));
    }

    [Fact]
    public async Task ListWindowsSanitizesTitlesAndMarksActive()
    {
        var action = new ListWindowsToolAction(new FakeWindowManager(
        [
            new WindowInfo("0x1", 0, "host", "unsafe\nname\u202e", true),
        ]));
        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("[active]", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("unsafe⏎name", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("\u202e", result.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnavailableWindowingFailsTruthfully()
    {
        var action = new ListWindowsToolAction(new ThrowingWindowManager());
        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("unavailable", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ToolExecutionRequest Request() =>
        new(new FastIntent("list_windows", new Dictionary<string, object?>(), 1), null, null);

    private sealed class FakeWindowManager(IReadOnlyList<WindowInfo> windows) : IWindowManager
    {
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) => Task.FromResult(windows);
    }

    private sealed class ThrowingWindowManager : IWindowManager
    {
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("no X11 session");
    }
}
