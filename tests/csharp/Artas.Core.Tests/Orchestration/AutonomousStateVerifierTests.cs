using Artas.Automation.Contracts;
using Artas.Core.Paths;
using Artas.Execution.Orchestration;
using Xunit;

namespace Artas.Core.Tests.Orchestration;

public sealed class AutonomousStateVerifierTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-state-verifier-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;

    public AutonomousStateVerifierTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
    }

    [Fact]
    public async Task FilePostconditionsUseRealTrustedRootState()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "notes.txt"), "hello");
        var verifier = new AutonomousStateVerifier();

        var exists = await verifier.VerifyAsync(Spec("file_exists", ("path", "notes.txt")), _root, CancellationToken.None);
        var contains = await verifier.VerifyAsync(Spec("file_contains", ("path", "notes.txt"), ("text", "hello")), _root, CancellationToken.None);
        var missingText = await verifier.VerifyAsync(Spec("file_not_contains", ("path", "notes.txt"), ("text", "secret")), _root, CancellationToken.None);
        var wrongText = await verifier.VerifyAsync(Spec("file_contains", ("path", "notes.txt"), ("text", "missing")), _root, CancellationToken.None);

        Assert.True(exists.Matches);
        Assert.True(contains.Matches);
        Assert.True(missingText.Matches);
        Assert.False(wrongText.Matches);
    }

    [Fact]
    public async Task PostconditionOutsideTrustedRootFailsClosed()
    {
        var verifier = new AutonomousStateVerifier();

        var result = await verifier.VerifyAsync(Spec("file_exists", ("path", "../outside.txt")), _root, CancellationToken.None);

        Assert.False(result.Matches);
    }

    [Fact]
    public async Task WindowElementEnabledUsesUniqueLiveElementState()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var element = Element("Save", enabled: true);
        var verifier = new AutonomousStateVerifier(new FakeWindowController(window), new FakeWindowElementInspector([element]));

        var result = await verifier.VerifyAsync(Spec("window_element_enabled", ("window_title", "Editor"), ("element_name", "Save")), _root, CancellationToken.None);

        Assert.True(result.Matches);
    }

    [Fact]
    public async Task WindowElementAbsentIsTrueOnlyForMissingUniqueScan()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var verifier = new AutonomousStateVerifier(new FakeWindowController(window), new FakeWindowElementInspector([]));

        var absent = await verifier.VerifyAsync(Spec("window_element_absent", ("window_title", "Editor"), ("element_name", "Save")), _root, CancellationToken.None);
        var exists = await verifier.VerifyAsync(Spec("window_element_exists", ("window_title", "Editor"), ("element_name", "Save")), _root, CancellationToken.None);

        Assert.True(absent.Matches);
        Assert.False(exists.Matches);
    }

    [Fact]
    public async Task AmbiguousElementDoesNotProveAnyWindowPostcondition()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var verifier = new AutonomousStateVerifier(new FakeWindowController(window), new FakeWindowElementInspector([Element("Save", enabled: true), Element("Save", enabled: true)]));

        var result = await verifier.VerifyAsync(Spec("window_element_enabled", ("window_title", "Editor"), ("element_name", "Save")), _root, CancellationToken.None);

        Assert.False(result.Matches);
    }

    [Fact]
    public async Task TruncatedWindowScanIsInconclusive()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var verifier = new AutonomousStateVerifier(new FakeWindowController(window), new FakeWindowElementInspector([], truncated: true));

        var result = await verifier.VerifyAsync(Spec("window_element_absent", ("window_title", "Editor"), ("element_name", "Save")), _root, CancellationToken.None);

        Assert.Null(result.Matches);
    }

    private static AutonomousStepVerification Spec(string type, params (string Key, object? Value)[] criteria) =>
        new(type, criteria.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));

    private static WindowElementInfo Element(string name, bool enabled) =>
        new(name, "push-button", enabled, Offscreen: false, StateKnown: true, GeometryKnown: true, 10, 10, 80, 30, new AccessibilityObjectReference("bus", "/object"));

    private sealed class FakeWindowController(WindowInfo window) : IWindowController
    {
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WindowInfo>>([window]);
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

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
