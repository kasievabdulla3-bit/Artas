using Artas.Automation;
using Artas.Automation.Contracts;
using Xunit;

namespace Artas.Core.Tests.Automation;

public sealed class SemanticScreenContextProviderTests
{
    [Fact]
    public async Task CaptureUsesFreshLastExternalWindowAndBoundedRedactedInteractiveElements()
    {
        var external = new WindowInfo("0x2", 0, "host", "Editor token-abcdefghijklmnopqrst", false, 99);
        var own = new WindowInfo("0x1", 0, "host", "Artas", true, 42);
        var controller = new FakeWindowController([own, external]);
        var inspector = new FakeWindowElementInspector([
            Element("structural", "panel", true, false),
            Element("Сохранить", "push-button", true, false),
            Element("token-abcdefghijklmnopqrst", "entry", true, false),
            Element("Удалить", "push-button", false, false),
            Element("offscreen", "push-button", true, true),
        ], truncated: true);
        var tracker = new FakeForegroundWindowTracker(external);
        var provider = new SemanticScreenContextProvider(controller, inspector, tracker, ownProcessId: 42);

        var snapshot = await provider.CaptureAsync(3, CancellationToken.None);

        Assert.True(snapshot.Available);
        Assert.True(snapshot.UsedLastExternalWindow);
        Assert.Equal("Editor [REDACTED_SECRET]", snapshot.WindowTitle);
        Assert.Equal(4, snapshot.ScannedElementCount);
        Assert.True(snapshot.ScanTruncated);
        Assert.Equal(3, snapshot.Elements.Count);
        Assert.Equal("Сохранить", snapshot.Elements[0].Name);
        Assert.Equal("push-button", snapshot.Elements[0].Role);
        Assert.Equal("Удалить", snapshot.Elements[1].Name);
        Assert.False(snapshot.Elements[1].Enabled);
        Assert.Equal("[REDACTED_SECRET]", snapshot.Elements[2].Name);
        Assert.DoesNotContain(snapshot.Elements, element => element.Name == "offscreen");
    }

    [Fact]
    public async Task CaptureDoesNotDescribeRandomBackgroundWindowWhenPaletteIsActive()
    {
        var own = new WindowInfo("0x1", 0, "host", "Artas", true, 42);
        var background = new WindowInfo("0x2", 0, "host", "Background", false, 99);
        var provider = new SemanticScreenContextProvider(new FakeWindowController([own, background]), new FakeWindowElementInspector([]), foregroundWindowTracker: null, ownProcessId: 42);

        var snapshot = await provider.CaptureAsync(10, CancellationToken.None);

        Assert.False(snapshot.Available);
        Assert.Empty(snapshot.Elements);
    }

    [Fact]
    public async Task CaptureUsesTopmostExternalWindowBehindPaletteWhenFocusHistoryIsUnavailable()
    {
        var own = new WindowInfo("0x1", 0, "host", "Artas", true, 42);
        var lower = new WindowInfo("0x2", 0, "host", "Lower external", false, 98);
        var upper = new WindowInfo("0x3", 0, "host", "Upper external", false, 99);
        var panel = new WindowInfo("0x4", -1, "host", "Panel", false, 100);
        var provider = new SemanticScreenContextProvider(
            new FakeWindowController([lower, own, upper, panel]),
            new FakeWindowElementInspector([Element("Save", "push-button", true, false)]),
            foregroundWindowTracker: null,
            stackingOrderProvider: new FakeStackingOrderProvider([lower.Id, upper.Id, own.Id, panel.Id]),
            ownProcessId: 42);

        var snapshot = await provider.CaptureAsync(10, CancellationToken.None);

        Assert.True(snapshot.Available);
        Assert.True(snapshot.UsedStackingFallback);
        Assert.Equal("Upper external", snapshot.WindowTitle);
    }

    [Fact]
    public void FormatterBoundsAndDisclosesTruncation()
    {
        var snapshot = new ScreenSemanticSnapshot(true, "Window", null, [new ScreenSemanticElement("Save", "push-button", true)], 30, true, true);

        var formatted = SemanticScreenContextFormatter.Format(snapshot, 240);

        Assert.Contains("window_title", formatted);
        Assert.Contains("truncated: yes", formatted);
        Assert.True(formatted.Length <= 240);
    }

    private static WindowElementInfo Element(string name, string role, bool enabled, bool offscreen) =>
        new(name, role, enabled, offscreen, true, true, 1, 1, 10, 10, new AccessibilityObjectReference(":1.1", "/" + Guid.NewGuid().ToString("N")));

    private sealed class FakeForegroundWindowTracker(WindowInfo window) : IForegroundWindowTracker
    {
        public WindowInfo? LastExternalWindow => window;

        public string? UnavailableReason => null;
    }

    private sealed class FakeStackingOrderProvider(IReadOnlyList<string> ids) : IWindowStackingOrderProvider
    {
        public Task<IReadOnlyList<string>> ListWindowIdsInStackingOrderAsync(CancellationToken cancellationToken) => Task.FromResult(ids);
    }

    private sealed class FakeWindowController(IReadOnlyList<WindowInfo> windows) : IWindowController
    {
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) => Task.FromResult(windows);
        public Task<bool> ActivateWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MinimizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MaximizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> RestoreWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MoveResizeWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<WindowGeometry?> GetWindowGeometryAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult<WindowGeometry?>(new WindowGeometry(0, 0, 800, 600));
        public Task<WindowWorkArea> GetPrimaryWorkAreaAsync(CancellationToken cancellationToken) => Task.FromResult(new WindowWorkArea(0, 0, 1920, 1080));
    }

    private sealed class FakeWindowElementInspector(IReadOnlyList<WindowElementInfo> elements, bool truncated = false) : IWindowElementInspector
    {
        public Task<WindowElementInspection> InspectWindowAsync(WindowInfo window, WindowGeometry? geometry, CancellationToken cancellationToken) =>
            Task.FromResult(new WindowElementInspection(WindowElementInspectionStatus.Success, elements, truncated));
    }
}
