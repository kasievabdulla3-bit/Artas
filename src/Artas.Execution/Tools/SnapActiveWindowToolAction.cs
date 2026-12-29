using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SnapActiveWindowToolAction(IWindowController windowController, IForegroundWindowTracker foregroundTracker) : IToolAction
{
    public ToolDefinition Definition { get; } = new("snap_active_window", "Move the last observed external foreground window to the left or right half of the work area.", ToolRiskLevel.LocalMutation, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadSide(request, out var side))
        {
            return ToolValidationResult.Blocked("Snap side must be left or right.");
        }

        var resolution = await ResolveAsync(cancellationToken, OptionalTitle(request)).ConfigureAwait(false);
        return resolution.Window is null
            ? ToolValidationResult.Blocked(resolution.Error!)
            : ToolValidationResult.Allowed($"{resolution.Window.Id}: {resolution.Window.Title}; side {side}");
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadSide(request, out var side))
        {
            return ToolExecutionResult.Blocked("Snap side must be left or right.");
        }

        var resolution = await ResolveAsync(cancellationToken, OptionalTitle(request)).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolExecutionResult.Blocked(resolution.Error!);
        }

        try
        {
            var area = await windowController.GetPrimaryWorkAreaAsync(cancellationToken).ConfigureAwait(false);
            if (area.Width < 200 || area.Height < 100)
            {
                return ToolExecutionResult.Blocked("The work area is too small for a safe half-screen snap.");
            }

            var width = area.Width / 2;
            var x = side == "left" ? area.X : area.X + width;
            var snappedWidth = side == "left" ? width : area.Width - width;
            var verified = await windowController.MoveResizeWindowAsync(resolution.Window.Id, x, area.Y, snappedWidth, area.Height, cancellationToken).ConfigureAwait(false);
            if (!verified)
            {
                return ToolExecutionResult.Failed("The window manager accepted the snap geometry, but the resulting window geometry was not verified.");
            }

            var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
            return ToolExecutionResult.Success($"Snapped window {side}: {title}", $"Geometry verified: x={x}, y={area.Y}, width={snappedWidth}, height={area.Height}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native window snap failed.", ex.Message);
        }
    }

    private async Task<(WindowInfo? Window, string? Error)> ResolveAsync(CancellationToken cancellationToken, string? title = null)
    {
        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(title))
            {
                return WindowTargetResolver.TryResolveByTitle(windows, title, out var matchedWindow, out var matchError)
                    ? (matchedWindow, null)
                    : (null, matchError);
            }

            return WindowTargetResolver.TryResolveTrackedExternal(foregroundTracker, windows, out var window, out var error)
                ? (window, null)
                : (null, error);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return (null, ex.Message);
        }
    }

    private static string? OptionalTitle(ToolExecutionRequest request) =>
        request.Intent.Arguments.TryGetValue("title", out var raw) ? raw?.ToString() : null;

    private static bool TryReadSide(ToolExecutionRequest request, out string side)
    {
        side = request.Intent.Arguments.TryGetValue("side", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        return side is "left" or "right";
    }
}
