using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ListWindowsToolAction(IWindowManager windowManager) : IToolAction
{
    private const int MaxDisplayedWindows = 50;

    public ToolDefinition Definition { get; } = new("list_windows", "List real native windows in the current desktop session without transmitting their titles externally.", ToolRiskLevel.ReadOnly, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var windows = await windowManager.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            return ToolValidationResult.Allowed($"{windows.Count} windows");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolValidationResult.Blocked(ex.Message);
        }
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var windows = await windowManager.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (windows.Count == 0)
            {
                return ToolExecutionResult.Success("No manageable native windows were reported by the current desktop session.");
            }

            var lines = new List<string> { $"Native windows reported locally: {windows.Count}" };
            foreach (var window in windows.Take(MaxDisplayedWindows))
            {
                var marker = window.IsActive ? "active" : "window";
                lines.Add($"• [{marker}] {ExternalTextSanitizer.SanitizeSingleLine(window.Title, 160)} — id {window.Id}, desktop {window.Desktop}");
            }

            if (windows.Count > MaxDisplayedWindows)
            {
                lines.Add($"…and {windows.Count - MaxDisplayedWindows} more windows not shown.");
            }

            return ToolExecutionResult.Success(lines[0], string.Join('\n', lines.Skip(1)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native window inventory is unavailable.", ex.Message);
        }
    }
}
