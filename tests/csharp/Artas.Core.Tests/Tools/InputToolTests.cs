using Artas.Automation.Contracts;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Input;
using Artas.Execution.Tools;
using Artas.Perception.Contracts;
using SkiaSharp;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class InputToolTests
{
    [Fact]
    public void KeyboardChordsAreCanonicalizedAndRiskDetected()
    {
        Assert.True(KeyboardChordParser.TryParse(" control + Return ", out var keys, out var error));
        Assert.Null(error);
        Assert.Equal(["ctrl", "enter"], keys);
        Assert.True(KeyboardChordParser.IsRisky(["alt", "f4"]));
        Assert.False(KeyboardChordParser.IsRisky(["ctrl", "v"]));
    }

    [Fact]
    public void ModifierOnlyAndUnknownChordsAreRejected()
    {
        Assert.True(KeyboardChordParser.TryParse("энтер", out var russianKeys, out _));
        Assert.Equal(["enter"], russianKeys);
        Assert.True(KeyboardChordParser.TryParse("стрелка вверх", out var arrowKeys, out _));
        Assert.Equal(["up"], arrowKeys);
        Assert.True(KeyboardChordParser.TryParse("контрл+с", out var russianCopy, out _));
        Assert.Equal(["ctrl", "c"], russianCopy);
        Assert.False(KeyboardChordParser.TryParse("ctrl+shift", out _, out _));
        Assert.False(KeyboardChordParser.TryParse("ctrl+nonsense", out _, out _));
    }

    [Fact]
    public async Task TypeTextActivatesTargetBeforeInjecting()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var windows = new FakeWindowController(window);
        var input = new FakeInputController();
        var result = await new TypeTextToolAction(windows, input).ExecuteAsync(Request("type_text", "Editor", text: "hello"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x20", windows.ActivatedId);
        Assert.Equal("hello", input.TypedText);
    }

    [Fact]
    public async Task TypeTextRejectsControlCharacters()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var result = await new TypeTextToolAction(new FakeWindowController(window), input).ExecuteAsync(Request("type_text", "Editor", text: "hello\n"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Null(input.TypedText);
    }

    [Fact]
    public async Task ActivationFailurePreventsTextInjection()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", false);
        var windows = new FakeWindowController(window) { ActivationResult = false };
        var input = new FakeInputController();
        var result = await new TypeTextToolAction(windows, input).ExecuteAsync(Request("type_text", "Editor", text: "hello"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Null(input.TypedText);
    }

    [Fact]
    public async Task OrdinaryChordInjectsWithoutConfirmation()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var result = await new PressKeysToolAction(new FakeWindowController(window), input).ExecuteAsync(Request("press_keys", "Editor", keys: "ctrl+v"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(["ctrl", "v"], input.PressedKeys);
    }

    [Fact]
    public async Task AutonomousRiskyChordRequiresExactApproval()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var action = new PressKeysToolAction(new FakeWindowController(window), input);
        var unapproved = await action.ExecuteAsync(Request("press_keys", "Editor", keys: "alt+f4", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Null(input.PressedKeys);

        var approved = await action.ExecuteAsync(Request("press_keys", "Editor", keys: "alt+f4", fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(["alt", "f4"], input.PressedKeys);
    }

    [Fact]
    public async Task DirectRiskyChordDoesNotRepeatConfirmation()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var action = new PressKeysToolAction(new FakeWindowController(window), input);
        var result = await action.ExecuteAsync(Request("press_keys", "Editor", keys: "alt+f4"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(["alt", "f4"], input.PressedKeys);
    }


    [Fact]
    public async Task AutonomousTypeTextRequiresSeparateExactApproval()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var action = new TypeTextToolAction(new FakeWindowController(window), input);
        var unapproved = await action.ExecuteAsync(Request("type_text", "Editor", text: "hello", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Contains("одобрение плана", unapproved.Message);
        Assert.Null(input.TypedText);

        var approved = await action.ExecuteAsync(Request("type_text", "Editor", text: "hello", fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("hello", input.TypedText);
    }

    [Fact]
    public async Task AutonomousTypeTextApprovalDoesNotCoverChangedText()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var action = new TypeTextToolAction(new FakeWindowController(window), input);
        var original = await action.ExecuteAsync(Request("type_text", "Editor", text: "hello", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var changed = await action.ExecuteAsync(Request("type_text", "Editor", text: "hello!", fingerprint: original.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(original.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(input.TypedText);
    }

    [Fact]
    public async Task AutonomousOrdinaryChordRequiresSeparateExactApproval()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var input = new FakeInputController();
        var action = new PressKeysToolAction(new FakeWindowController(window), input);
        var unapproved = await action.ExecuteAsync(Request("press_keys", "Editor", keys: "enter", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Null(input.PressedKeys);

        var approved = await action.ExecuteAsync(Request("press_keys", "Editor", keys: "enter", fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(["enter"], input.PressedKeys);
    }

    [Fact]
    public async Task MoveCursorInjectsAndVerifiesCoordinates()
    {
        var input = new FakeInputController();
        var result = await new MoveCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true))).ExecuteAsync(CoordinateRequest("move_cursor", 500, 300), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(new CursorPosition(500, 300), input.Position);
    }

    [Fact]
    public async Task CursorCoordinatesOutsideDisplayTopologyAreBlocked()
    {
        var input = new FakeInputController();
        var result = await new MoveCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true))).ExecuteAsync(CoordinateRequest("move_cursor", 5000, 300), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Equal(new CursorPosition(0, 0), input.Position);
    }


    [Fact]
    public async Task WindowBoundMoveCanTargetWindowOutsidePrimaryWorkArea()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)) { WorkArea = new WindowWorkArea(0, 0, 100, 100) };
        var input = new FakeInputController();
        var result = await new MoveCursorToolAction(input, windows).ExecuteAsync(CoordinateRequest("move_cursor", 500, 300, windowTitle: "Editor"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(new CursorPosition(500, 300), input.Position);
    }

    [Fact]
    public async Task WindowBoundCoordinatesOutsideWindowGeometryAreBlocked()
    {
        var input = new FakeInputController();
        var action = new MoveCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));

        var outside = await action.ExecuteAsync(CoordinateRequest("move_cursor", 900, 300, windowTitle: "Editor"), CancellationToken.None);
        var emptyTitle = await action.ExecuteAsync(CoordinateRequest("move_cursor", 500, 300, windowTitle: " "), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, outside.Status);
        Assert.Contains("outside the bound window", outside.Message);
        Assert.Equal(ToolExecutionStatus.Blocked, emptyTitle.Status);
        Assert.Equal(new CursorPosition(0, 0), input.Position);
    }

    [Fact]
    public async Task NegativeCoordinatesAreAcceptedInsideLeftMonitorTopology()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true))
        {
            Monitors = [new DisplayMonitorGeometry(-1920, 0, 1920, 1080), new DisplayMonitorGeometry(0, 0, 1920, 1080)],
        };
        var input = new FakeInputController();

        var result = await new MoveCursorToolAction(input, windows).ExecuteAsync(CoordinateRequest("move_cursor", -100, 500), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(new CursorPosition(-100, 500), input.Position);
    }

    [Fact]
    public async Task CoordinatesInMonitorTopologyGapAreBlocked()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true))
        {
            Monitors = [new DisplayMonitorGeometry(-1920, 0, 1000, 1080), new DisplayMonitorGeometry(0, 0, 1920, 1080)],
        };
        var input = new FakeInputController();

        var result = await new MoveCursorToolAction(input, windows).ExecuteAsync(CoordinateRequest("move_cursor", -500, 500), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("display topology", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new CursorPosition(0, 0), input.Position);
    }

    [Fact]
    public async Task NegativeCoordinateClickDoesNotDiscloseOrAttemptVisualCapture()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true))
        {
            Monitors = [new DisplayMonitorGeometry(-1920, 0, 1920, 1080)],
        };
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows, new CoordinateInputVisualVerifier(provider, 1));

        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", -100, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.False(unapproved.ConfirmationFacts?.LocalVisualVerification);
        Assert.DoesNotContain("небольшую область экрана", unapproved.Message);

        var approved = await action.ExecuteAsync(CoordinateRequest("click_cursor", -100, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(new CursorAction(-100, 300, CursorButton.Left, false), input.ClickedAction);
        Assert.Equal(0, provider.CaptureCount);
        Assert.DoesNotContain("Local visual verification", approved.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClickApprovalIsInvalidatedWhenMonitorTopologyChanges()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        windows.Monitors = [new DisplayMonitorGeometry(0, 0, 2560, 1440)];
        var changed = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(input.ClickedAction);
    }

    [Fact]
    public async Task ClickConfirmationDisclosesAndReportsLocalVisualEvidence()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4, (1, 1, SKColors.Black)));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)), new CoordinateInputVisualVerifier(provider, 1));
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.True(unapproved.ConfirmationFacts?.LocalVisualVerification);
        Assert.Contains("небольшую область экрана", unapproved.Message);
        Assert.Contains("изображение не записывается в файл и не передаётся", unapproved.Message);

        var approved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Contains("1 of 16 differing pixels", approved.UserFacingDetail);
        Assert.Contains("not semantic proof", approved.UserFacingDetail);
        Assert.Equal(new ScreenCaptureRegion(420, 220, 160, 160), provider.Consent?.Region);
        Assert.Equal(2, provider.CaptureCount);
    }

    [Fact]
    public async Task ClickApprovalIsInvalidatedWhenVisualCaptureDisclosureStateChanges()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)), new CoordinateInputVisualVerifier(provider, 1));
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        provider.IsCaptureAvailable = false;
        var changed = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.False(changed.ConfirmationFacts?.LocalVisualVerification);
        Assert.DoesNotContain("небольшую область экрана", changed.Message);
        Assert.Null(input.ClickedAction);
        Assert.Equal(0, provider.CaptureCount);
    }

    [Fact]
    public async Task DirectScrollDoesNotCapturePixelsWithoutExactConfirmation()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4));
        var input = new FakeInputController();
        var action = new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)), new CoordinateInputVisualVerifier(provider, 1));

        var result = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 1), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(0, provider.CaptureCount);
        Assert.DoesNotContain("Local visual verification", result.UserFacingDetail);
    }

    [Fact]
    public async Task AutonomousScrollUsesConfirmedLocalVisualEvidence()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4));
        var input = new FakeInputController();
        var action = new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)), new CoordinateInputVisualVerifier(provider, 1));
        var unapproved = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 1, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.True(unapproved.ConfirmationFacts?.LocalVisualVerification);
        Assert.Contains("небольшую область экрана", unapproved.Message);

        var approved = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 1, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(2, provider.CaptureCount);
        Assert.Contains("detected no differing pixels", approved.UserFacingDetail);
    }

    [Fact]
    public async Task DragVisualEvidenceIsCapturedAroundEndpoint()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4));
        var input = new FakeInputController();
        var action = new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)), new CoordinateInputVisualVerifier(provider, 1));
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.True(unapproved.ConfirmationFacts?.LocalVisualVerification);
        var approved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(new ScreenCaptureRegion(420, 220, 160, 160), provider.Consent?.Region);
        Assert.Equal(2, provider.CaptureCount);
    }

    [Fact]
    public async Task DirectClickInjectsWithoutConfirmation()
    {
        var input = new FakeInputController();
        var result = await new ClickCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, origin: ToolExecutionOrigin.DirectUser), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.NotNull(input.ClickedAction);
    }

    [Fact]
    public async Task BareDirectClickUsesCurrentCursorPosition()
    {
        var input = new FakeInputController();
        await input.MoveCursorAsync(123, 234, CancellationToken.None);
        var request = new ToolExecutionRequest(
            new FastIntent("click_cursor", new Dictionary<string, object?> { ["button"] = "left", ["double"] = false }, 1),
            null,
            null,
            ToolExecutionOrigin.DirectUser);

        var result = await new ClickCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(new CursorAction(123, 234, CursorButton.Left, false), input.ClickedAction);
    }

    [Fact]
    public async Task DirectDragInjectsWithoutConfirmation()
    {
        var input = new FakeInputController();
        var result = await new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(DragRequest(100, 200, 500, 300, origin: ToolExecutionOrigin.DirectUser), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.NotNull(input.Dragged);
    }

    [Fact]
    public async Task ClickRequiresExactApprovalBeforeInjection()
    {
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));
        var request = CoordinateRequest("click_cursor", 500, 300, button: "right", doubleClick: true, origin: ToolExecutionOrigin.AutonomousPlan);
        var unapproved = await action.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Null(input.ClickedAction);

        var approved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, button: "right", doubleClick: true, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(new CursorAction(500, 300, CursorButton.Right, true), input.ClickedAction);
    }

    [Fact]
    public async Task WindowBoundClickActivatesWindowBeforeInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Contains("window 'Editor'", unapproved.Message + unapproved.UserFacingDetail);
        Assert.Contains("will be activated", unapproved.Message);
        Assert.Null(windows.ActivatedId);
        Assert.Null(input.ClickedAction);

        var approved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("0x20", windows.ActivatedId);
        Assert.Equal(new CursorAction(500, 300, CursorButton.Left, false), input.ClickedAction);
        Assert.Contains("bound window is the active managed window", approved.UserFacingDetail);
    }

    [Fact]
    public async Task WindowBoundClickReportsChangedFocusAsPostInjectionEvidence()
    {
        var target = new WindowInfo("0x20", 0, "host", "Editor", true);
        var windows = new FakeWindowController(target);
        var input = new FakeInputController();
        input.AfterClickStarted = () => windows.Windows =
        [
            target with { IsActive = false },
            new WindowInfo("0x30", 0, "host", "Browser", true),
        ];
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var approved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.NotNull(input.ClickedAction);
        Assert.Contains("focus is now on 'Browser' [0x30]", approved.UserFacingDetail);
        Assert.Contains("legitimate effect of the input or an external focus change", approved.UserFacingDetail);
    }

    [Fact]
    public async Task WindowBoundClickApprovalIsInvalidatedByGeometryChange()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        windows.Geometry = new WindowGeometry(100, 0, 800, 600);
        var changed = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(windows.ActivatedId);
        Assert.Null(input.ClickedAction);
    }

    [Fact]
    public async Task WindowBoundClickRevalidatesActivationGeometryBeforeInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)) { GeometryAfterActivation = new WindowGeometry(100, 0, 800, 600) };
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var changedAfterActivation = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changedAfterActivation.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changedAfterActivation.ApprovalFingerprint);
        Assert.Null(input.ClickedAction);

        var approved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: changedAfterActivation.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.NotNull(input.ClickedAction);
    }

    [Fact]
    public async Task WindowBoundClickOcclusionPreventsInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)) { OcclusionResult = WindowOcclusionResult.Occluded("window 'Overlay' [0x30]") };
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var result = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("covered by managed window 'Overlay'", result.Message);
        Assert.Equal((500, 300, 500, 300), windows.InspectedSegment);
        Assert.Null(input.ClickedAction);
    }

    [Fact]
    public async Task WindowBoundClickUnavailableOcclusionEvidencePreventsInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)) { OcclusionResult = WindowOcclusionResult.Unavailable("stacking unavailable") };
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var result = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("could not be proven", result.Message);
        Assert.Null(input.ClickedAction);
    }

    [Fact]
    public async Task WindowBoundClickActivationFailurePreventsInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", false)) { ActivationResult = false };
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var result = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("could not be activated", result.Message);
        Assert.Null(input.ClickedAction);
    }

    [Fact]
    public async Task ClickCursorApprovalIsInvalidatedByDisplayTopologyChange()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new ClickCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        windows.Monitors = [new DisplayMonitorGeometry(0, 0, 1600, 900)];
        var changed = await action.ExecuteAsync(CoordinateRequest("click_cursor", 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(input.ClickedAction);
    }

    [Fact]
    public async Task MoveCursorUnavailableBackendIsBlockedBeforeInjection()
    {
        var input = new FakeInputController { IsInputInjectionAvailable = false };
        var result = await new MoveCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(CoordinateRequest("move_cursor", 500, 300), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("unavailable", result.Message);
        Assert.Equal(new CursorPosition(0, 0), input.Position);
    }

    [Fact]
    public async Task TypeTextUnavailableBackendIsBlockedBeforeWindowActivationOrApproval()
    {
        var window = new WindowInfo("0x20", 0, "host", "Editor", true);
        var windows = new FakeWindowController(window);
        var input = new FakeInputController { IsInputInjectionAvailable = false };
        var result = await new TypeTextToolAction(windows, input)
            .ExecuteAsync(Request("type_text", "Editor", text: "hello", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("unavailable", result.Message);
        Assert.Null(result.ApprovalFingerprint);
        Assert.Null(windows.ActivatedId);
        Assert.Null(input.TypedText);
    }

    [Fact]
    public async Task ScrollCursorInjectsAfterCoordinateVerification()
    {
        var input = new FakeInputController();
        var result = await new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(new CursorPosition(500, 300), input.Position);
        Assert.Equal((0, -4), input.ScrollDelta);
        Assert.Contains("cannot be independently verified", result.UserFacingDetail);
    }

    [Fact]
    public async Task AutonomousScrollRequiresSeparateExactApproval()
    {
        var input = new FakeInputController();
        var action = new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));
        var unapproved = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Contains("одобрение плана", unapproved.Message);
        Assert.True(unapproved.ConfirmationFacts!.InputInjection);
        Assert.True(unapproved.ConfirmationFacts.PartialMutationPossible);
        Assert.Contains("автоматически не откатываются", unapproved.ConfirmationFacts.CancellationMeaning);
        Assert.Null(input.ScrollDelta);

        var approved = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal((0, -4), input.ScrollDelta);

        var changedInput = new FakeInputController();
        var changedAction = new ScrollCursorToolAction(changedInput, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));
        var changed = await changedAction.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 5, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(changedInput.ScrollDelta);
    }

    [Fact]
    public async Task ScrollCursorApprovalIsInvalidatedByDisplayTopologyChange()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new ScrollCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        windows.Monitors = [new DisplayMonitorGeometry(0, 0, 1600, 900)];
        var changed = await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(input.ScrollDelta);
    }

    [Fact]
    public async Task WindowBoundScrollActivatesWindowBeforeInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var result = await new ScrollCursorToolAction(input, windows)
            .ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, windowTitle: "Editor"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("0x20", windows.ActivatedId);
        Assert.Equal((0, -4), input.ScrollDelta);
        Assert.Contains("bound window is the active managed window", result.UserFacingDetail);
    }

    [Fact]
    public async Task ScrollCursorRejectsInvalidDirectionAndStepBounds()
    {
        var input = new FakeInputController();
        var action = new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));

        Assert.Equal(ToolExecutionStatus.Blocked, (await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "sideways", steps: 3), CancellationToken.None)).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 0), CancellationToken.None)).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await action.ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 21), CancellationToken.None)).Status);
        Assert.Null(input.ScrollDelta);
        Assert.Equal(new CursorPosition(0, 0), input.Position);
    }

    [Fact]
    public async Task ScrollCursorUnavailableBackendIsBlockedBeforeApproval()
    {
        var input = new FakeInputController { IsInputInjectionAvailable = false };
        var result = await new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("unavailable", result.Message);
        Assert.Null(result.ApprovalFingerprint);
        Assert.Null(input.ScrollDelta);
    }

    [Fact]
    public async Task ScrollCursorDoesNotInjectWhenMoveCannotBeVerified()
    {
        var input = new FakeInputController { MovePositionOverride = new CursorPosition(490, 300) };
        var result = await new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("no scroll was injected", result.Message);
        Assert.Null(input.ScrollDelta);
    }

    [Fact]
    public async Task ScrollCursorReportsPostInjectionCursorDriftHonestly()
    {
        var input = new FakeInputController { PositionAfterScroll = new CursorPosition(520, 300) };
        var result = await new ScrollCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(CoordinateRequest("scroll_cursor", 500, 300, direction: "down", steps: 4, windowTitle: "Editor"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Equal((0, -4), input.ScrollDelta);
        Assert.Contains("verify the application", result.Message);
        Assert.Contains("bound window is the active managed window", result.UserFacingDetail);
    }

    [Fact]
    public async Task DragCursorRequiresExactApprovalBeforeInjection()
    {
        var input = new FakeInputController();
        var action = new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, button: "right", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.True(unapproved.ConfirmationFacts!.InputInjection);
        Assert.True(unapproved.ConfirmationFacts.PartialMutationPossible);
        Assert.Contains("автоматически не откатывается", unapproved.ConfirmationFacts.CancellationMeaning);
        Assert.Null(input.Dragged);

        var approved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, button: "right", fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(new CursorDrag(100, 200, 500, 300, CursorButton.Right), input.Dragged);
        Assert.Contains("cannot be independently verified", approved.UserFacingDetail);

        var changed = await action.ExecuteAsync(DragRequest(100, 200, 501, 300, button: "right", fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
    }

    [Fact]
    public async Task WindowBoundDragIncludesWindowGeometryInExactApproval()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new DragCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Contains("window 'Editor'", unapproved.Message + unapproved.UserFacingDetail);
        Assert.Contains("geometry 0,0 800x600", unapproved.ConfirmationFacts!.Target);

        windows.Geometry = new WindowGeometry(100, 0, 800, 600);
        var changed = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(input.Dragged);
    }

    [Fact]
    public async Task WindowBoundDragInspectsCompleteEndpointSegmentBeforeInjection()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new DragCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var result = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal((100, 200, 500, 300), windows.InspectedSegment);
        Assert.NotNull(input.Dragged);
        Assert.Contains("bound window is the active managed window", result.UserFacingDetail);
    }

    [Fact]
    public async Task DragCursorRejectsInvalidEndpointsAndButton()
    {
        var input = new FakeInputController();
        var action = new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));

        Assert.Equal(ToolExecutionStatus.Blocked, (await action.ExecuteAsync(DragRequest(100, 200, 100, 200, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None)).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await action.ExecuteAsync(DragRequest(100, 200, 5000, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None)).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await action.ExecuteAsync(DragRequest(100, 200, 500, 300, button: "sideways", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None)).Status);
        Assert.Null(input.Dragged);
    }

    [Fact]
    public async Task DragCursorUnavailableBackendIsBlockedBeforeApproval()
    {
        var input = new FakeInputController { IsInputInjectionAvailable = false };
        var result = await new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)))
            .ExecuteAsync(DragRequest(100, 200, 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("unavailable", result.Message);
        Assert.Null(result.ApprovalFingerprint);
        Assert.Null(input.Dragged);
    }

    [Fact]
    public async Task DragCursorApprovalIsInvalidatedByDisplayTopologyChange()
    {
        var windows = new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true));
        var input = new FakeInputController();
        var action = new DragCursorToolAction(input, windows);
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        windows.Monitors = [new DisplayMonitorGeometry(0, 0, 1600, 900)];
        var changed = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changed.Status);
        Assert.NotEqual(unapproved.ApprovalFingerprint, changed.ApprovalFingerprint);
        Assert.Null(input.Dragged);
    }

    [Fact]
    public async Task DragCursorReportsPostInjectionCursorDriftHonestly()
    {
        var input = new FakeInputController { PositionAfterDrag = new CursorPosition(480, 300) };
        var action = new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var result = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, fingerprint: unapproved.ApprovalFingerprint, windowTitle: "Editor", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.NotNull(input.Dragged);
        Assert.Contains("partial drag/drop effects", result.Message);
        Assert.Contains("bound window is the active managed window", result.UserFacingDetail);
    }

    [Fact]
    public async Task DragCursorReportsOuterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var input = new FakeInputController { DragException = new OperationCanceledException() };
        var action = new DragCursorToolAction(input, new FakeWindowController(new WindowInfo("0x20", 0, "host", "Editor", true)));
        var unapproved = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        var result = await action.ExecuteAsync(DragRequest(100, 200, 500, 300, fingerprint: unapproved.ApprovalFingerprint, origin: ToolExecutionOrigin.AutonomousPlan), cancellation.Token);

        Assert.Equal(ToolExecutionStatus.Cancelled, result.Status);
    }

    private static ToolExecutionRequest Request(string tool, string window, string? text = null, string? keys = null, string? fingerprint = null, ToolExecutionOrigin origin = ToolExecutionOrigin.DirectUser)
    {
        var arguments = new Dictionary<string, object?> { ["window_title"] = window };
        if (text is not null) arguments["text"] = text;
        if (keys is not null) arguments["keys"] = keys;
        return new ToolExecutionRequest(new FastIntent(tool, arguments, 1), null, fingerprint is null ? null : new ToolApproval(tool, fingerprint), origin);
    }


    private static ToolExecutionRequest CoordinateRequest(string tool, int x, int y, string? button = null, bool? doubleClick = null, string? fingerprint = null, string? direction = null, int? steps = null, string? windowTitle = null, ToolExecutionOrigin origin = ToolExecutionOrigin.DirectUser)
    {
        var arguments = new Dictionary<string, object?> { ["x"] = x, ["y"] = y };
        if (button is not null) arguments["button"] = button;
        if (doubleClick is not null) arguments["double"] = doubleClick.Value;
        if (direction is not null) arguments["direction"] = direction;
        if (steps is not null) arguments["steps"] = steps.Value;
        if (windowTitle is not null) arguments["window_title"] = windowTitle;
        return new ToolExecutionRequest(new FastIntent(tool, arguments, 1), null, fingerprint is null ? null : new ToolApproval(tool, fingerprint), origin);
    }

    private static ToolExecutionRequest DragRequest(int startX, int startY, int endX, int endY, string? button = null, string? fingerprint = null, string? windowTitle = null, ToolExecutionOrigin origin = ToolExecutionOrigin.DirectUser)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["start_x"] = startX,
            ["start_y"] = startY,
            ["end_x"] = endX,
            ["end_y"] = endY,
        };
        if (button is not null) arguments["button"] = button;
        if (windowTitle is not null) arguments["window_title"] = windowTitle;
        return new ToolExecutionRequest(new FastIntent("drag_cursor", arguments, 1), null, fingerprint is null ? null : new ToolApproval("drag_cursor", fingerprint), origin);
    }

    private static byte[] Png(int width, int height, params (int X, int Y, SKColor Color)[] changedPixels)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        foreach (var (x, y, color) in changedPixels)
        {
            bitmap.SetPixel(x, y, color);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class FakeScreenContextProvider : IScreenContextProvider, IAsyncDisposable
    {
        private readonly Queue<object> _captures;
        private FakeSession? _session;

        public FakeScreenContextProvider(params object[] captures)
        {
            _captures = new Queue<object>(captures);
        }

        public bool IsCaptureAvailable { get; set; } = true;
        public string? CaptureUnavailableReason => null;
        public ScreenCaptureConsent? Consent { get; private set; }
        public int CaptureCount { get; private set; }

        public Task<IScreenCaptureSession> StartCaptureAsync(ScreenCaptureConsent consent, CancellationToken cancellationToken)
        {
            Consent = consent;
            _session = new FakeSession(consent, this);
            return Task.FromResult<IScreenCaptureSession>(_session);
        }

        public async ValueTask DisposeAsync()
        {
            if (_session is not null)
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
        }

        private object NextCapture() => _captures.Count == 0 ? throw new InvalidDataException("no capture left") : _captures.Dequeue();

        private sealed class FakeSession(ScreenCaptureConsent consent, FakeScreenContextProvider owner) : IScreenCaptureSession
        {
            public ScreenCaptureConsent Consent { get; } = consent;
            public bool Disposed { get; private set; }

            public Task<ReadOnlyMemory<byte>> CapturePngAsync(CancellationToken cancellationToken)
            {
                owner.CaptureCount++;
                var capture = owner.NextCapture();
                if (capture is Exception exception)
                {
                    throw exception;
                }

                return Task.FromResult<ReadOnlyMemory<byte>>((byte[])capture);
            }

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class FakeInputController : IInputController
    {
        public bool IsInputInjectionAvailable { get; set; } = true;
        public string? TypedText { get; private set; }
        public IReadOnlyList<string>? PressedKeys { get; private set; }
        public CursorPosition Position { get; private set; } = new(0, 0);
        public CursorAction? ClickedAction { get; private set; }
        public CursorDrag? Dragged { get; private set; }
        public (int DeltaX, int DeltaY)? ScrollDelta { get; private set; }
        public CursorPosition? MovePositionOverride { get; set; }
        public CursorPosition? PositionAfterScroll { get; set; }
        public CursorPosition? PositionAfterDrag { get; set; }
        public Exception? DragException { get; set; }
        public Action? AfterClickStarted { get; set; }
        public Task MoveCursorAsync(int x, int y, CancellationToken cancellationToken)
        {
            Position = MovePositionOverride ?? new CursorPosition(x, y);
            return Task.CompletedTask;
        }
        public Task<CursorPosition> GetCursorPositionAsync(CancellationToken cancellationToken) => Task.FromResult(Position);
        public Task ClickAsync(CursorAction action, CancellationToken cancellationToken)
        {
            ClickedAction = action;
            Position = new CursorPosition(action.X, action.Y);
            AfterClickStarted?.Invoke();
            return Task.CompletedTask;
        }
        public Task DragAsync(CursorDrag drag, CancellationToken cancellationToken)
        {
            if (DragException is not null)
            {
                throw DragException;
            }

            Dragged = drag;
            Position = PositionAfterDrag ?? new CursorPosition(drag.EndX, drag.EndY);
            return Task.CompletedTask;
        }

        public Task ScrollAsync(int deltaX, int deltaY, CancellationToken cancellationToken)
        {
            ScrollDelta = (deltaX, deltaY);
            if (PositionAfterScroll is not null)
            {
                Position = PositionAfterScroll;
            }

            return Task.CompletedTask;
        }

        public Task TypeTextAsync(string text, CancellationToken cancellationToken)
        {
            TypedText = text;
            return Task.CompletedTask;
        }
        public Task PressKeysAsync(IReadOnlyList<string> canonicalKeys, CancellationToken cancellationToken)
        {
            PressedKeys = canonicalKeys;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWindowController(WindowInfo window) : IWindowController, IWindowOcclusionInspector, ICoordinateSpaceProvider
    {
        public string? ActivatedId { get; private set; }
        public bool ActivationResult { get; set; } = true;
        public WindowWorkArea WorkArea { get; set; } = new(0, 0, 1920, 1080);
        public IReadOnlyList<DisplayMonitorGeometry> Monitors { get; set; } = [new DisplayMonitorGeometry(0, 0, 1920, 1080)];
        public Exception? CoordinateSpaceException { get; set; }
        public WindowGeometry Geometry { get; set; } = new(0, 0, 800, 600);
        public WindowGeometry? GeometryAfterActivation { get; set; }
        public WindowOcclusionResult OcclusionResult { get; set; } = WindowOcclusionResult.Visible;
        public (int StartX, int StartY, int EndX, int EndY)? InspectedSegment { get; private set; }
        public IReadOnlyList<WindowInfo> Windows { get; set; } = [window];
        public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken) => Task.FromResult(Windows);
        public Task<bool> ActivateWindowAsync(string windowId, CancellationToken cancellationToken)
        {
            ActivatedId = windowId;
            if (ActivationResult && GeometryAfterActivation is not null)
            {
                Geometry = GeometryAfterActivation;
            }

            return Task.FromResult(ActivationResult);
        }
        public Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MinimizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MaximizeWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> RestoreWindowAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> MoveResizeWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<WindowGeometry?> GetWindowGeometryAsync(string windowId, CancellationToken cancellationToken) => Task.FromResult<WindowGeometry?>(Geometry);
        public Task<WindowWorkArea> GetPrimaryWorkAreaAsync(CancellationToken cancellationToken) => Task.FromResult(WorkArea);
        public Task<CoordinateSpace> GetCoordinateSpaceAsync(CancellationToken cancellationToken) =>
            CoordinateSpaceException is not null ? throw CoordinateSpaceException : Task.FromResult(new CoordinateSpace(Monitors, "fake-monitor-topology"));
        public Task<WindowOcclusionResult> InspectSegmentAsync(WindowInfo targetWindow, int startX, int startY, int endX, int endY, CancellationToken cancellationToken)
        {
            InspectedSegment = (startX, startY, endX, endY);
            return Task.FromResult(OcclusionResult);
        }
    }
}
