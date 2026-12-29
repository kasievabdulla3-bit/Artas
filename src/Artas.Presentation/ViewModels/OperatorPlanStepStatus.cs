namespace Artas.Presentation.ViewModels;

public enum OperatorPlanStepStatus
{
    Queued,
    Running,
    Verifying,
    Completed,
    Failed,
    VerificationFailed,
    Blocked,
    Skipped,
    Paused,
    Cancelled,
    ConfirmationRequired,
}
