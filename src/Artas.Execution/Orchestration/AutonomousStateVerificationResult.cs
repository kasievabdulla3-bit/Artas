namespace Artas.Execution.Orchestration;

public sealed record AutonomousStateVerificationResult(bool? Matches, string Detail);
