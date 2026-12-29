namespace Artas.Execution.Orchestration;

public sealed record PausedAutonomousRun(
    string Command,
    IReadOnlyList<AutonomousStep> Plan,
    string RunId,
    int NextStepIndex,
    IReadOnlyList<CommandStepResult> Steps,
    int RecoveryDepth,
    string TrustedRootPath,
    DateTimeOffset PausedAtUtc);
