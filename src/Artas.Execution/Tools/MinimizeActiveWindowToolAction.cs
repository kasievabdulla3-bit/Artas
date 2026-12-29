using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class MinimizeActiveWindowToolAction(IWindowController windowController, IForegroundWindowTracker foregroundTracker) : ActiveWindowToolActionBase(windowController, foregroundTracker)
{
    public override ToolDefinition Definition { get; } = new("minimize_active_window", "Minimize the last observed external foreground window.", ToolRiskLevel.LocalMutation, false, false, false);

    protected override string OperationPastTense => "Свернул окно";

    protected override Task<bool> PerformAsync(string windowId, CancellationToken cancellationToken) =>
        WindowController.MinimizeWindowAsync(windowId, cancellationToken);

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!IsAllWindows(request))
        {
            return await base.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var title = request.Intent.Arguments.TryGetValue("title", out var raw) ? raw?.ToString() : null;
        if (string.IsNullOrWhiteSpace(title))
        {
            return ToolExecutionResult.Blocked("Для сворачивания всех окон приложения нужно название приложения.");
        }

        try
        {
            var windows = await WindowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            var matches = WindowTargetResolver.FindByTitle(windows, title, out var error);
            if (matches.Length == 0)
            {
                return ToolExecutionResult.Blocked(error ?? "Окна не найдены.");
            }

            var minimized = 0;
            foreach (var window in matches.Take(30))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await WindowController.MinimizeWindowAsync(window.Id, cancellationToken).ConfigureAwait(false))
                {
                    minimized++;
                }
            }

            return minimized == 0
                ? ToolExecutionResult.Failed("Window manager accepted none of the matching minimize operations.")
                : ToolExecutionResult.Success($"Свернул окон «{title}»: {minimized} из {matches.Length}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось свернуть окна приложения.", ex.Message);
        }
    }

    private static bool IsAllWindows(ToolExecutionRequest request) =>
        request.Intent.Arguments.TryGetValue("all_windows", out var raw) && raw is bool all && all;
}
