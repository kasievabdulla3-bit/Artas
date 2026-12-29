namespace Artas.Core.Customization;

public sealed record CustomCommandExecutionResult(
    CustomCommandExecutionStatus Status,
    string Message,
    int CompletedActions,
    int TotalActions,
    bool ConfirmationRequiredSkipped);
