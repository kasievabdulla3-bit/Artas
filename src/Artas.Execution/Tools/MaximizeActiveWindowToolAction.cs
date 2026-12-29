using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class MaximizeActiveWindowToolAction(IWindowController windowController, IForegroundWindowTracker foregroundTracker) : ActiveWindowToolActionBase(windowController, foregroundTracker)
{
    public override ToolDefinition Definition { get; } = new("maximize_active_window", "Maximize the last observed external foreground window.", ToolRiskLevel.LocalMutation, false, false, false);

    protected override string OperationPastTense => "Развернул окно";

    protected override Task<bool> PerformAsync(string windowId, CancellationToken cancellationToken) =>
        WindowController.MaximizeWindowAsync(windowId, cancellationToken);
}
