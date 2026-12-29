using Artas.Automation;
using Artas.Automation.Contracts;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class WindowControlTests
{
    [Fact]
    public void PollingForegroundTrackerSelectsActiveExternalWindow()
    {
        var windows = new[]
        {
            new WindowInfo("1", 0, "host", "Artas", true, 10),
            new WindowInfo("2", 0, "host", "Editor", false, 20),
            new WindowInfo("3", 0, "host", "Browser", true, 20),
        };

        var selected = PollingForegroundWindowTracker.SelectExternalActive(windows, ownProcessId: 10);

        Assert.Equal("3", selected?.Id);
    }

    [Fact]
    public async Task FocusExactTitleActivatesMatchingWindow()
    {
        var controller = new FakeController([new WindowInfo("0x10", 0, "host", "Editor", false)]);
        var result = await new FocusWindowToolAction(controller).ExecuteAsync(Request("focus_window", "editor"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x10", controller.ActivatedId);
    }

    [Fact]
    public async Task DuplicateWindowTitleUsesTopmostMatch()
    {
        var controller = new FakeController([
            new WindowInfo("0x10", 0, "host", "Editor — one", false),
            new WindowInfo("0x11", 0, "host", "Editor — two", false),
        ]);
        var result = await new FocusWindowToolAction(controller).ExecuteAsync(Request("focus_window", "Editor"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x10", controller.ActivatedId);
    }

    [Fact]
    public async Task DirectCloseClosesMatchingWindowWithoutConfirmation()
    {
        var controller = new FakeController([new WindowInfo("0x10", 0, "host", "Editor", false)]);
        var result = await new CloseWindowToolAction(controller, new FakeTracker()).ExecuteAsync(
            new ToolExecutionRequest(new FastIntent("close_window", new Dictionary<string, object?> { ["title"] = "Editor" }, 1), null, null), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x10", controller.ClosedId);
    }

    [Fact]
    public async Task CloseApplicationCanMatchSingleWindowByProcessName()
    {
        var controller = new FakeController([new WindowInfo("0x30", 0, "host", "GitHub", false, 123, "chrome")]);
        var result = await new CloseWindowToolAction(controller, new FakeTracker()).ExecuteAsync(
            new ToolExecutionRequest(new FastIntent("close_window", new Dictionary<string, object?> { ["title"] = "chrome" }, 1), null, null), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x30", controller.ClosedId);
    }

    [Fact]
    public async Task CloseRequiresExactApprovalFingerprintBeforeClosing()
    {
        var window = new WindowInfo("0x10", 0, "host", "Editor", false);
        var controller = new FakeController([window]);
        var action = new CloseWindowToolAction(controller, new FakeTracker());
        var unapproved = await action.ExecuteAsync(Request("close_window", "Editor"), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Null(controller.ClosedId);

        var approved = await action.ExecuteAsync(Request("close_window", "Editor", unapproved.ApprovalFingerprint), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("0x10", controller.ClosedId);
    }

    [Fact]
    public async Task ChangedWindowStateDoesNotReuseOldCloseApproval()
    {
        var controller = new FakeController([new WindowInfo("0x10", 0, "host", "Editor", false)]);
        var action = new CloseWindowToolAction(controller, new FakeTracker());
        var unapproved = await action.ExecuteAsync(Request("close_window", "Editor"), CancellationToken.None);
        controller.Windows = [new WindowInfo("0x10", 1, "host", "Editor", false)];

        var result = await action.ExecuteAsync(Request("close_window", "Editor", unapproved.ApprovalFingerprint), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.Null(controller.ClosedId);
    }

    private static ToolExecutionRequest Request(string tool, string title, string? fingerprint = null) =>
        new(new FastIntent(tool, new Dictionary<string, object?> { ["title"] = title }, 1), null,
            fingerprint is null ? null : new ToolApproval(tool, fingerprint),
            tool == "close_window" ? ToolExecutionOrigin.AutonomousPlan : ToolExecutionOrigin.DirectUser);

    [Fact]
    public async Task MinimizeUsesLastExternalForegroundWindowRatherThanPalette()
    {
        var external = new WindowInfo("0x20", 0, "host", "Browser", false, 400);
        var controller = new FakeController([external, new WindowInfo("0x21", 0, "host", "Artas", true, 999)]);
        var action = new MinimizeActiveWindowToolAction(controller, new FakeTracker(external));

        var result = await action.ExecuteAsync(ActiveRequest("minimize_active_window"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x20", controller.MinimizedId);
    }


    [Fact]
    public async Task MinimizeAllMatchingWindowsUsesEveryProcessMatch()
    {
        var controller = new FakeController([
            new WindowInfo("0x30", 0, "host", "GitHub", false, 123, "chrome"),
            new WindowInfo("0x31", 0, "host", "YouTube", false, 123, "chrome"),
        ]);
        var action = new MinimizeActiveWindowToolAction(controller, new FakeTracker());
        var request = new ToolExecutionRequest(new FastIntent("minimize_active_window", new Dictionary<string, object?> { ["title"] = "chrome", ["all_windows"] = true }, 1), null, null);

        var result = await action.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(["0x30", "0x31"], controller.MinimizedIds);
    }

    [Fact]
    public async Task SnapLeftUsesHalfTheWorkArea()
    {
        var external = new WindowInfo("0x20", 0, "host", "Browser", false, 400);
        var controller = new FakeController([external]);
        var action = new SnapActiveWindowToolAction(controller, new FakeTracker(external));

        var result = await action.ExecuteAsync(ActiveRequest("snap_active_window", "left"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal((0, 0, 960, 1080), controller.MovedGeometry);
    }

    [Fact]
    public async Task CloseWithoutTitleTargetsLastExternalForegroundWindow()
    {
        var external = new WindowInfo("0x20", 0, "host", "Browser", false, 400);
        var controller = new FakeController([external, new WindowInfo("0x21", 0, "host", "Artas", true, 999)]);
        var action = new CloseWindowToolAction(controller, new FakeTracker(external));
        var unapproved = await action.ExecuteAsync(ActiveRequest("close_window"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Contains("Browser", unapproved.UserFacingDetail, StringComparison.Ordinal);

        var approved = await action.ExecuteAsync(ActiveRequestWithApproval("close_window", unapproved.ApprovalFingerprint!), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("0x20", controller.ClosedId);
    }

    private static ToolExecutionRequest ActiveRequest(string tool, string? side = null)
    {
        var arguments = new Dictionary<string, object?>();
        if (side is not null)
        {
            arguments["side"] = side;
        }

        return new ToolExecutionRequest(new FastIntent(tool, arguments, 1), null, null,
            tool == "close_window" ? ToolExecutionOrigin.AutonomousPlan : ToolExecutionOrigin.DirectUser);
    }

    private static ToolExecutionRequest ActiveRequestWithApproval(string tool, string fingerprint) =>
        new(new FastIntent(tool, new Dictionary<string, object?>(), 1), null, new ToolApproval(tool, fingerprint),
            tool == "close_window" ? ToolExecutionOrigin.AutonomousPlan : ToolExecutionOrigin.DirectUser);

    private sealed class FakeTracker(WindowInfo? window = null) : IForegroundWindowTracker
    {
        public WindowInfo? LastExternalWindow => window;
        public string? UnavailableReason => null;
    }

    private sealed class FakeController(IReadOnlyList<WindowInfo> windows) : IWindowController
    {
        public IReadOnlyList<WindowInfo> Windows { get; set; } = windows;
        public string? ActivatedId { get; private set; }
        public string? ClosedId { get; private set; }
        public string? MinimizedId { get; private set; }
        public List<string> MinimizedIds { get; } = [];
        public (int X, int Y, int Width, int Height)? MovedGeometry { get; private set; }

        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) => Task.FromResult(Windows);
        public Task<bool> ActivateWindowAsync(string windowId, CancellationToken cancellationToken)
        {
            ActivatedId = windowId;
            return Task.FromResult(true);
        }
        public Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken)
        {
            ClosedId = windowId;
            return Task.FromResult(true);
        }
        public Task<bool> MinimizeWindowAsync(string windowId, CancellationToken cancellationToken)
        {
            MinimizedId = windowId;
            MinimizedIds.Add(windowId);
            return Task.FromResult(true);
        }
        public Task<bool> MaximizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> RestoreWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MoveResizeWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken)
        {
            MovedGeometry = (x, y, width, height);
            return Task.FromResult(true);
        }
        public Task<WindowGeometry?> GetWindowGeometryAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult<WindowGeometry?>(new WindowGeometry(0, 0, 800, 600));
        public Task<WindowWorkArea> GetPrimaryWorkAreaAsync(CancellationToken cancellationToken) => Task.FromResult(new WindowWorkArea(0, 0, 1920, 1080));
    }
}
