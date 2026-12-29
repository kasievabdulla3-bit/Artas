using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class MoveCursorToolAction(IInputController inputController, IWindowController windowController) : IToolAction
{
    public ToolDefinition Definition { get; } = new("move_cursor", "Move the native cursor to validated coordinates, optionally bound to an exact native window.", ToolRiskLevel.LocalMutation, false, false, true);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!inputController.IsInputInjectionAvailable)
        {
            return ToolValidationResult.Blocked("Native cursor movement is unavailable because no supported input-injection backend is available on this platform/session.");
        }

        var validation = await CoordinateInputValidator.ValidateAsync(request, windowController, cancellationToken).ConfigureAwait(false);
        return validation.Error is null ? ToolValidationResult.Allowed(Target(validation)) : ToolValidationResult.Blocked(validation.Error);
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!inputController.IsInputInjectionAvailable)
        {
            return ToolExecutionResult.Blocked("Native cursor movement is unavailable because no supported input-injection backend is available on this platform/session.");
        }

        var validation = await CoordinateInputValidator.ValidateAsync(request, windowController, cancellationToken).ConfigureAwait(false);
        if (validation.Error is not null)
        {
            return ToolExecutionResult.Blocked(validation.Error);
        }

        try
        {
            await inputController.MoveCursorAsync(validation.X, validation.Y, cancellationToken).ConfigureAwait(false);
            var position = await inputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
            return Math.Abs(position.X - validation.X) <= 2 && Math.Abs(position.Y - validation.Y) <= 2
                ? ToolExecutionResult.Success($"Moved cursor to {position.X}, {position.Y}.")
                : ToolExecutionResult.Failed($"Cursor move was requested for {validation.X}, {validation.Y}, but the verified position is {position.X}, {position.Y}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native cursor movement failed.", ex.Message);
        }
    }

    private static string Target(CoordinateInputValidator.CoordinateInputValidation validation) =>
        $"{validation.X},{validation.Y}; {validation.BoundaryEvidence}";
}
