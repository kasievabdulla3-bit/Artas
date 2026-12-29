using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class FocusWindowToolAction(IWindowController windowController) : IToolAction
{
    public ToolDefinition Definition { get; } = new("focus_window", "Activate one unambiguously matched native window.", ToolRiskLevel.LocalMutation, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        return resolution.Window is null
            ? ToolValidationResult.Blocked(resolution.Error!)
            : ToolValidationResult.Allowed($"{resolution.Window.Id}: {resolution.Window.Title}");
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolExecutionResult.Blocked(resolution.Error!);
        }

        try
        {
            var activated = await windowController.ActivateWindowAsync(resolution.Window.Id, cancellationToken).ConfigureAwait(false);
            var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
            return activated
                ? ToolExecutionResult.Success($"Focused window: {title}")
                : ToolExecutionResult.Failed($"Activation request was sent to '{title}', but the window manager did not confirm focus.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native window activation failed.", ex.Message);
        }
    }

    private async Task<(WindowInfo? Window, string? Error)> ResolveAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var title = request.Intent.Arguments.TryGetValue("title", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            return WindowTargetResolver.TryResolveByTitle(windows, title, out var window, out var error)
                ? (window, null)
                : (null, error);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return (null, ex.Message);
        }
    }
}
