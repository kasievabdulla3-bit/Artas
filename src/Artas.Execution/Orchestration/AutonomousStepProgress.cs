namespace Artas.Execution.Orchestration;

public sealed record AutonomousStepProgress(int StepNumber, int StepCount, string Instruction);
