using Artas.Core.Tools;

namespace Artas.Execution.Orchestration;

public enum AutonomousOrchestrationStatus
{
    Completed,
    ConfirmationRequired,
    Blocked,
    Failed,
    VerificationFailed,
    Cancelled,
    PlanningFailed,
    Paused,
}

public sealed record AutonomousPlannerOutcome(IReadOnlyList<AutonomousStep>? Steps, string? Error, string? Diagnostic);

public sealed record AutonomousRecoveryContext(int FailedStepIndex, AutonomousStep FailedStep, AutonomousStepVerification? Verification, string Evidence, string ToolMessage);

public sealed record AutonomousOrchestrationResult(
    AutonomousOrchestrationStatus Status,
    string Message,
    IReadOnlyList<AutonomousStep> Plan,
    IReadOnlyList<CommandStepResult> Steps,
    ToolExecutionResult? PendingConfirmation,
    int? PendingStepIndex,
    string? PlannerDiagnostic,
    string? RunId = null,
    AutonomousRecoveryContext? Recovery = null,
    int? NextStepIndex = null);
