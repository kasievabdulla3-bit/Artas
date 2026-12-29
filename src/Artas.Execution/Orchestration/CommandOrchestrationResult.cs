using Artas.Core.Tools;

namespace Artas.Execution.Orchestration;

public sealed record CommandOrchestrationResult(
    CommandOrchestrationStatus Status,
    string Message,
    IReadOnlyList<CommandStepResult> Steps,
    ToolExecutionResult? PendingConfirmation,
    int? PendingStepIndex = null);
