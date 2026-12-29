using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public abstract class WindowInputToolActionBase(IWindowController windowController, IInputController inputController, IForegroundWindowTracker? foregroundTracker = null) : IToolAction
{
    public abstract ToolDefinition Definition { get; }

    public abstract Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    public abstract Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    protected async Task<(WindowInfo? Window, string? Error)> ResolveWindowAsync(ToolExecutionRequest request, CancellationToken cancellationToken, bool requireInputBackend = true)
    {
        if (requireInputBackend && !inputController.IsInputInjectionAvailable)
        {
            return (null, "Native input injection is unavailable in this desktop session.");
        }

        var title = request.Intent.Arguments.TryGetValue("window_title", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(title) && foregroundTracker is not null)
            {
                return WindowTargetResolver.TryResolveTrackedExternal(foregroundTracker, windows, out var trackedWindow, out var trackedError)
                    ? (trackedWindow, null)
                    : (null, trackedError);
            }

            return WindowTargetResolver.TryResolveByTitle(windows, title, out var window, out var error)
                ? (window, null)
                : (null, error);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return (null, ex.Message);
        }
    }

    protected async Task<string?> ActivateForInputAsync(WindowInfo window, CancellationToken cancellationToken)
    {
        if (!inputController.IsInputInjectionAvailable)
        {
            return "Native input injection is unavailable in this desktop session.";
        }

        try
        {
            var activated = await windowController.ActivateWindowAsync(window.Id, cancellationToken).ConfigureAwait(false);
            return activated ? null : "The target window could not be activated; input was not injected.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ex.Message;
        }
    }

    protected async Task<bool> TargetStillFocusedAsync(WindowInfo window, CancellationToken cancellationToken)
    {
        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            return windows.FirstOrDefault(candidate => string.Equals(candidate.Id, window.Id, StringComparison.Ordinal))?.IsActive == true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return false;
        }
    }

    protected IWindowController WindowController => windowController;

    protected IInputController InputController => inputController;
}
