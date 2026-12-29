namespace Artas.Presentation.ViewModels;

public sealed record OperatorConfirmationSnapshot(
    OperatorConfirmationKind Kind,
    OperatorConfirmationOrigin Origin,
    OperatorConfirmationActionKind ActionKind,
    OperatorConfirmationRisk Risk,
    OperatorConfirmationPlanPurpose PlanPurpose,
    string? ToolName,
    string? TargetSummary,
    string? TrustedRootPath,
    IReadOnlyList<string> TargetPaths,
    int? AffectedItemCount,
    long? AffectedByteCount,
    int? PlanStepCount,
    bool? Destructive,
    bool? Irreversible,
    bool? InputInjection,
    bool? ExternalTransmissionPossible,
    bool? FileMutation,
    bool? PartialMutationPossible,
    bool? AdditionalExactConfirmationsPossible,
    string ConsequenceSummary,
    string CancellationMeaning,
    bool ExactFingerprintBound,
    bool DetailsIncomplete,
    string ExactTextFallback)
{
    public bool? LocalVisualVerification { get; init; }
}
