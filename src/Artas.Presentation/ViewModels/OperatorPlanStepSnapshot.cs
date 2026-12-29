using Artas.Core.Tools;

namespace Artas.Presentation.ViewModels;

public sealed record OperatorPlanStepSnapshot(
    int Index,
    int DisplayNumber,
    string Instruction,
    string? Tool,
    string ArgumentSummary,
    IReadOnlyList<int> DependsOn,
    OperatorPlanStepStatus Status,
    string? VerificationSummary,
    string? MessageSummary,
    long? DurationMs,
    ToolRiskLevel? RiskLevel,
    bool? UsesNetwork,
    bool? TouchesFiles,
    bool? CanInjectInput,
    bool IsRedacted,
    bool IsTruncated,
    bool IsUncertain,
    bool IsUnavailable);
