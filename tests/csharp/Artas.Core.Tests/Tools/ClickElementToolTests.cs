using Artas.Automation.Contracts;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ClickElementToolTests
{
    [Fact]
    public async Task DirectSafeSemanticClickRunsWithoutConfirmation()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element())));

        var result = await action.ExecuteAsync(Request(origin: ToolExecutionOrigin.DirectUser), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Single(input.Clicks);
    }

    [Fact]
    public async Task DirectSafeSemanticClickCanTargetActiveWindowWithoutTitle()
    {
        var input = new FakeInput();
        var tracker = new FakeTracker(new WindowInfo("0x20", 0, "host", "Editor", false));
        var action = CreateAction(input, new FakeInspector(Inspection(Element())), tracker: tracker);

        var result = await action.ExecuteAsync(Request(origin: ToolExecutionOrigin.DirectUser, omitWindow: true), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Single(input.Clicks);
    }

    [Fact]
    public async Task ApprovalIsRequiredBeforeSemanticClick()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element())));

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.Empty(input.Clicks);
        Assert.Contains("accessibility-объекту", result.Message);
    }

    [Fact]
    public async Task ApprovedClickUsesFreshElementCenterAndReportsEvidence()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element())));
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        var click = Assert.Single(input.Clicks);
        Assert.Equal(225, click.X);
        Assert.Equal(210, click.Y);
        Assert.Equal(CursorButton.Left, click.Button);
        Assert.Contains("позиция указателя", approved.UserFacingDetail);
        Assert.Contains("Семантический эффект", approved.UserFacingDetail);
    }

    [Fact]
    public async Task ApprovedRightClickUsesRightMouseButton()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element())));
        var unapproved = await action.ExecuteAsync(Request(button: "right"), CancellationToken.None);

        Assert.NotNull(unapproved.ConfirmationFacts);
        Assert.True(unapproved.ConfirmationFacts!.InputInjection);
        Assert.Contains("реальный клик указателя", unapproved.ConfirmationFacts.ConsequenceSummary);
        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!, "right"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(CursorButton.Right, Assert.Single(input.Clicks).Button);
    }

    [Fact]
    public async Task UnsupportedMouseButtonIsBlockedBeforeInspection()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element())));

        var result = await action.ExecuteAsync(Request(button: "middle"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("левый и правый клик", result.Message);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task DuplicateExactNamesAreBlockedBecauseUniquenessIsNotProven()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element(), Element(path: "/other"))));
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Blocked, unapproved.Status);

        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint ?? "bad"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, approved.Status);
        Assert.Contains("не однозначен", approved.Message);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task DisabledElementIsNotClicked()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(Inspection(Element(enabled: false))));

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("отключён", result.Message);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task UnknownStateOrGeometryBlocksClick()
    {
        var input = new FakeInput();
        var unknownState = new WindowElementInfo("Сохранить", "push-button", true, false, false, true, 200, 200, 50, 20, new AccessibilityObjectReference(":1.1", "/state"));
        var unknownGeometry = new WindowElementInfo("Сохранить", "push-button", true, false, true, false, 0, 0, 0, 0, new AccessibilityObjectReference(":1.1", "/geometry"));
        var stateAction = CreateAction(input, new FakeInspector(Inspection(unknownState)));
        var geometryAction = CreateAction(input, new FakeInspector(Inspection(unknownGeometry)));

        var stateResult = await stateAction.ExecuteAsync(Request(), CancellationToken.None);
        var geometryResult = await geometryAction.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, stateResult.Status);
        Assert.Contains("состояние", stateResult.Message);
        Assert.Equal(ToolExecutionStatus.Blocked, geometryResult.Status);
        Assert.Contains("геометри", geometryResult.Message);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task TruncatedTreeBlocksClickBecauseUniquenessCannotBeProven()
    {
        var input = new FakeInput();
        var action = CreateAction(input, new FakeInspector(new WindowElementInspection(WindowElementInspectionStatus.Success, [Element()], true)));

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("уникальность", result.Message);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task MovedElementGeometryInvalidatesPriorApproval()
    {
        var input = new FakeInput();
        var inspector = new FakeInspector(Inspection(Element()), Inspection(Element()), Inspection(Element(x: 210)));
        var action = CreateAction(input, inspector);
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        var result = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task RecreatedAccessibilityObjectInvalidatesPriorApproval()
    {
        var input = new FakeInput();
        var inspector = new FakeInspector(Inspection(Element(path: "/one")), Inspection(Element(path: "/one")), Inspection(Element(path: "/two")));
        var action = CreateAction(input, inspector);
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        var result = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.Contains("изменился после подтверждения", result.Message);
        Assert.Empty(input.Clicks);
    }

    [Fact]
    public async Task SemanticActionIsPreferredForLeftClickAndDoesNotNeedPointerInjection()
    {
        var input = new FakeInput { IsInputInjectionAvailable = false };
        var gateway = new FakeActionGateway(new AccessibilityActionResolution(AccessibilityActionResolutionStatus.Ready, new AccessibilityActionInfo(0, "Click", "Performs the default action")));
        var action = CreateAction(input, new FakeInspector(Inspection(Element())), gateway);
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Contains("semantic action Click", unapproved.UserFacingDetail);
        Assert.NotNull(unapproved.ConfirmationFacts);
        Assert.False(unapproved.ConfirmationFacts!.InputInjection);
        Assert.Contains("без инъекции указателя", unapproved.ConfirmationFacts.ConsequenceSummary);
        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Empty(input.Clicks);
        Assert.Equal(1, gateway.InvokeCalls);
        Assert.Contains("accessibility action", approved.UserFacingDetail);
        Assert.Contains("указатель не использовался", approved.UserFacingDetail);
    }

    [Fact]
    public async Task DirectClickCanUseUniqueSubstringElementMatchWithoutConfirmation()
    {
        var input = new FakeInput();
        var element = Element() with { Name = "Сохранить документ" };
        var action = CreateAction(input, new FakeInspector(Inspection(element)), new FakeActionGateway(new AccessibilityActionResolution(AccessibilityActionResolutionStatus.NotSupported)));

        var result = await action.ExecuteAsync(Request(origin: ToolExecutionOrigin.DirectUser), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Single(input.Clicks);
    }

    [Fact]
    public async Task RightClickUsesPointerEvenWhenSemanticActionExists()
    {
        var input = new FakeInput();
        var gateway = new FakeActionGateway(new AccessibilityActionResolution(AccessibilityActionResolutionStatus.Ready, new AccessibilityActionInfo(0, "Click", "Performs the default action")));
        var action = CreateAction(input, new FakeInspector(Inspection(Element())), gateway);
        var unapproved = await action.ExecuteAsync(Request(button: "right"), CancellationToken.None);

        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!, "right"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(CursorButton.Right, Assert.Single(input.Clicks).Button);
        Assert.Equal(0, gateway.InvokeCalls);
    }

    [Fact]
    public async Task RejectedSemanticActionDoesNotFallBackToPointer()
    {
        var input = new FakeInput();
        var gateway = new FakeActionGateway(
            new AccessibilityActionResolution(AccessibilityActionResolutionStatus.Ready, new AccessibilityActionInfo(0, "Click", "Performs the default action")),
            AccessibilityActionInvocationStatus.Rejected);
        var action = CreateAction(input, new FakeInspector(Inspection(Element())), gateway);
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, approved.Status);
        Assert.Empty(input.Clicks);
        Assert.Contains("не подтвердил активацию", approved.Message);
    }

    [Fact]
    public async Task AmbiguousSemanticActionsFallBackToExactPointerClick()
    {
        var input = new FakeInput();
        var gateway = new FakeActionGateway(new AccessibilityActionResolution(AccessibilityActionResolutionStatus.NoUnambiguousDefault));
        var action = CreateAction(input, new FakeInspector(Inspection(Element())), gateway);
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Contains("способ: указатель", unapproved.UserFacingDetail);
        var approved = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Single(input.Clicks);
        Assert.Equal(0, gateway.InvokeCalls);
    }

    [Fact]
    public async Task SemanticModalityChangeInvalidatesPriorApproval()
    {
        var input = new FakeInput();
        var ready = new AccessibilityActionResolution(AccessibilityActionResolutionStatus.Ready, new AccessibilityActionInfo(0, "Click", "Performs the default action"));
        var unavailable = new AccessibilityActionResolution(AccessibilityActionResolutionStatus.NotSupported);
        var gateway = new FakeActionGateway(AccessibilityActionInvocationStatus.Invoked, ready, ready, unavailable);
        var action = CreateAction(input, new FakeInspector(Inspection(Element())), gateway);
        var unapproved = await action.ExecuteAsync(Request(), CancellationToken.None);

        var result = await action.ExecuteAsync(Request(unapproved.ApprovalFingerprint!), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.Contains("изменился после подтверждения", result.Message);
        Assert.Empty(input.Clicks);
        Assert.Equal(0, gateway.InvokeCalls);
    }

    private static ClickElementToolAction CreateAction(FakeInput input, IWindowElementInspector inspector, IWindowElementActionGateway? gateway = null, IForegroundWindowTracker? tracker = null) =>
        new(new FakeController(), input, inspector, gateway ?? new FakeActionGateway(), tracker);

    private static WindowElementInfo Element(bool enabled = true, bool offscreen = false, string path = "/element", int x = 200) =>
        new("Сохранить", "push-button", enabled, offscreen, true, true, x, 200, 50, 20, new AccessibilityObjectReference(":1.1", path));

    private static WindowElementInspection Inspection(params WindowElementInfo[] elements) =>
        new(WindowElementInspectionStatus.Success, elements, false);

    private static ToolExecutionRequest Request(string? fingerprint = null, string button = "left", ToolExecutionOrigin origin = ToolExecutionOrigin.AutonomousPlan, bool omitWindow = false)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["element_name"] = "Сохранить",
            ["button"] = button,
        };
        if (!omitWindow)
        {
            arguments["window_title"] = "Editor";
        }

        return new ToolExecutionRequest(new FastIntent("click_element", arguments, 1), null, fingerprint is null ? null : new ToolApproval("click_element", fingerprint), origin);
    }

    private sealed class FakeTracker(WindowInfo? window) : IForegroundWindowTracker
    {
        public WindowInfo? LastExternalWindow => window;
        public string? UnavailableReason => null;
    }

    private sealed class FakeController : IWindowController
    {
        private readonly WindowInfo _window = new("0x20", 0, "host", "Editor", false);
        private bool _active;
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<WindowInfo>>([_window with { IsActive = _active }]);
        public Task<bool> ActivateWindowAsync(string windowId, CancellationToken cancellationToken)
        {
            _active = true;
            return Task.FromResult(true);
        }
        public Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MinimizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MaximizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> RestoreWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MoveResizeWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<WindowGeometry?> GetWindowGeometryAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult<WindowGeometry?>(new WindowGeometry(100, 100, 500, 400));
        public Task<WindowWorkArea> GetPrimaryWorkAreaAsync(CancellationToken cancellationToken) => Task.FromResult(new WindowWorkArea(0, 0, 1920, 1080));
    }

    private sealed class FakeInput : IInputController
    {
        public bool IsInputInjectionAvailable { get; set; } = true;
        public List<CursorAction> Clicks { get; } = [];
        public Task MoveCursorAsync(int x, int y, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<CursorPosition> GetCursorPositionAsync(CancellationToken cancellationToken) => Task.FromResult(Clicks.Count == 0 ? new CursorPosition(0, 0) : new CursorPosition(Clicks[^1].X, Clicks[^1].Y));
        public Task DragAsync(CursorDrag drag, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ClickAsync(CursorAction action, CancellationToken cancellationToken)
        {
            Clicks.Add(action);
            return Task.CompletedTask;
        }
        public Task ScrollAsync(int deltaX, int deltaY, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task TypeTextAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PressKeysAsync(IReadOnlyList<string> canonicalKeys, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeActionGateway : IWindowElementActionGateway
    {
        private readonly AccessibilityActionResolution? _resolution;
        private readonly Queue<AccessibilityActionResolution>? _remaining;
        private readonly AccessibilityActionInvocationStatus _invocationStatus;

        public FakeActionGateway(AccessibilityActionResolution? resolution = null, AccessibilityActionInvocationStatus invocationStatus = AccessibilityActionInvocationStatus.Invoked)
        {
            _resolution = resolution ?? new AccessibilityActionResolution(AccessibilityActionResolutionStatus.NotSupported);
            _invocationStatus = invocationStatus;
        }

        public FakeActionGateway(AccessibilityActionInvocationStatus invocationStatus, params AccessibilityActionResolution[] resolutions)
        {
            _remaining = new Queue<AccessibilityActionResolution>(resolutions);
            _invocationStatus = invocationStatus;
        }

        public int InvokeCalls { get; private set; }
        public Task<AccessibilityActionResolution> ResolveDefaultActionAsync(AccessibilityObjectReference reference, CancellationToken cancellationToken)
        {
            if (_remaining is not null)
            {
                var resolution = _remaining.Count > 1 ? _remaining.Dequeue() : _remaining.Peek();
                return Task.FromResult(resolution);
            }

            return Task.FromResult(_resolution!);
        }
        public Task<AccessibilityActionInvocationStatus> InvokeActionAsync(AccessibilityObjectReference reference, AccessibilityActionInfo action, CancellationToken cancellationToken)
        {
            InvokeCalls++;
            return Task.FromResult(_invocationStatus);
        }
    }

    private sealed class FakeInspector(params WindowElementInspection[] inspections) : IWindowElementInspector
    {
        private readonly Queue<WindowElementInspection> _remaining = new(inspections);
        public Task<WindowElementInspection> InspectWindowAsync(WindowInfo window, WindowGeometry? geometry, CancellationToken cancellationToken)
        {
            var inspection = _remaining.Count > 1 ? _remaining.Dequeue() : _remaining.Peek();
            return Task.FromResult(inspection);
        }
    }
}
