using Artas.Core.Tools;

namespace Artas.Execution.Orchestration;

public sealed record AutonomousStepFinished(
    int StepIndex,
    int StepCount,
    string Instruction,
    string Tool,
    ToolExecutionStatus Status,
    string Message,
    bool VerificationFailed,
    string? VerificationDetail,
    bool? VerificationMatches,
    long DurationMs);
