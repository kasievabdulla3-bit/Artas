namespace Artas.Core.Tools;

public sealed record ToolExecutionResult(
    ToolExecutionStatus Status,
    string Message,
    string? UserFacingDetail = null,
    string? ApprovalFingerprint = null)
{
    public bool AllowsRecoveryPlanning { get; init; }

    public ToolConfirmationFacts? ConfirmationFacts { get; init; }

    public IReadOnlyList<string>? OutputPaths { get; init; }

    public bool OutputIsComplete { get; init; }

    public string? OutputText { get; init; }

    public static ToolExecutionResult Success(string message, string? detail = null) =>
        new(ToolExecutionStatus.Success, message, detail);

    public static ToolExecutionResult Failed(string message, string? detail = null) =>
        new(ToolExecutionStatus.Failed, message, detail);

    public static ToolExecutionResult Blocked(string message, string? detail = null) =>
        new(ToolExecutionStatus.Blocked, message, detail);

    public static ToolExecutionResult ConfirmationRequired(string message, string? detail = null, string? approvalFingerprint = null, ToolConfirmationFacts? confirmationFacts = null) =>
        new(ToolExecutionStatus.RequiresConfirmation, message, detail, approvalFingerprint) { ConfirmationFacts = confirmationFacts };

    public static ToolExecutionResult Cancelled() =>
        new(ToolExecutionStatus.Cancelled, "Operation cancelled.");

    public static ToolExecutionResult Skipped(string message, string? detail = null) =>
        new(ToolExecutionStatus.Skipped, message, detail);
}
