namespace Artas.Execution.Orchestration;

public enum CommandOrchestrationStatus
{
    NotDeterministic,
    Completed,
    ConfirmationRequired,
    Blocked,
    Failed,
    Cancelled,
}
