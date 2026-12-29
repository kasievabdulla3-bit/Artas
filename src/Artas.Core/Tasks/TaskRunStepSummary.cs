namespace Artas.Core.Tasks;

public sealed record TaskRunStepSummary(int Number, string Instruction, string? Tool, string? Status, long? DurationMs, string? VerificationDetail, IReadOnlyList<int>? DependsOn = null);
