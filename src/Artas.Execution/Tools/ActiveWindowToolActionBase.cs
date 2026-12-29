using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public abstract class ActiveWindowToolActionBase(IWindowController windowController, IForegroundWindowTracker foregroundTracker) : IToolAction
{
    public abstract ToolDefinition Definition { get; }

    protected abstract string OperationPastTense { get; }

    protected abstract Task<bool> PerformAsync(string windowId, CancellationToken cancellationToken);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(cancellationToken, OptionalTitle(request)).ConfigureAwait(false);
        return resolution.Window is null
            ? ToolValidationResult.Blocked(resolution.Error!)
            : ToolValidationResult.Allowed($"{resolution.Window.Id}: {resolution.Window.Title}");
    }

    public virtual async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(cancellationToken, OptionalTitle(request)).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolExecutionResult.Blocked(resolution.Error!);
        }

        try
        {
            var completed = await PerformAsync(resolution.Window.Id, cancellationToken).ConfigureAwait(false);
            var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
            return completed
                ? ToolExecutionResult.Success($"{OperationPastTense}: {title}")
                : ToolExecutionResult.Failed($"The window manager accepted the request for '{title}', but the requested state was not verified.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native window operation failed.", ex.Message);
        }
    }

    protected async Task<(WindowInfo? Window, string? Error)> ResolveAsync(CancellationToken cancellationToken, string? title = null)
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

    protected IWindowController WindowController => windowController;
}
