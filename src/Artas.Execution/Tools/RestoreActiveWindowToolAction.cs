using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class RestoreActiveWindowToolAction(IWindowController windowController, IForegroundWindowTracker foregroundTracker) : ActiveWindowToolActionBase(windowController, foregroundTracker)
{
    public override ToolDefinition Definition { get; } = new("restore_active_window", "Remove maximized state from the last observed external foreground window.", ToolRiskLevel.LocalMutation, false, false, false);

    protected override string OperationPastTense => "Восстановил окно";

    protected override Task<bool> PerformAsync(string windowId, CancellationToken cancellationToken) =>
        WindowController.RestoreWindowAsync(windowId, cancellationToken);
}
