namespace Artas.Core.Tools;

public sealed record ToolValidationResult(
    ToolValidationStatus Status,
    string Explanation,
    string? ExactTarget = null,
    string? ApprovalFingerprint = null)
{
    public bool AllowsRecoveryPlanning { get; init; }

    public ToolConfirmationFacts? ConfirmationFacts { get; init; }

    public static ToolValidationResult Allowed(string? exactTarget = null) =>
        new(ToolValidationStatus.Allowed, "Action target validated.", exactTarget);

    public static ToolValidationResult RequiresConfirmation(string explanation, string exactTarget, string approvalFingerprint, ToolConfirmationFacts? confirmationFacts = null) =>
        new(ToolValidationStatus.RequiresConfirmation, explanation, exactTarget, approvalFingerprint) { ConfirmationFacts = confirmationFacts };

    public static ToolValidationResult Blocked(string explanation, string? exactTarget = null) =>
        new(ToolValidationStatus.Blocked, explanation, exactTarget);
}
