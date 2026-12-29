using System.Security.Cryptography;
using System.Text;
using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class DragCursorToolAction(IInputController inputController, IWindowController windowController, CoordinateInputVisualVerifier? visualVerifier = null) : IToolAction
{
    private readonly CoordinateInputVisualVerifier _visualVerifier = visualVerifier ?? new CoordinateInputVisualVerifier(null);

    public ToolDefinition Definition { get; } = new("drag_cursor", "Move the native cursor through a bounded drag path between validated coordinates, optionally bound to an exact native window, after exact confirmation.", ToolRiskLevel.Destructive, false, false, true);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var validation = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (validation.Error is not null)
        {
            return ToolValidationResult.Blocked(validation.Error);
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed(validation.Target);
        }

        return ToolValidationResult.RequiresConfirmation(
            Explanation(validation),
            validation.Target!,
            validation.Fingerprint!,
            ConfirmationFacts(validation));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var validation = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (validation.Error is not null)
        {
            return ToolExecutionResult.Blocked(validation.Error);
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan
            && (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, validation.Fingerprint, StringComparison.Ordinal)))
        {
            return ToolExecutionResult.ConfirmationRequired(
                Explanation(validation),
                validation.Target!,
                validation.Fingerprint!,
                ConfirmationFacts(validation));
        }

        if (validation.Binding is not null)
        {
            var activationError = await CoordinateInputValidator.ActivateBindingAsync(windowController, validation.Binding, cancellationToken).ConfigureAwait(false);
            if (activationError is not null)
            {
                return ToolExecutionResult.Failed(activationError);
            }

            var refreshed = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
            if (refreshed.Error is not null)
            {
                return ToolExecutionResult.Failed("The bound window could not be revalidated after activation; no drag was injected.", refreshed.Error);
            }

            if (!string.Equals(refreshed.Fingerprint, validation.Fingerprint, StringComparison.Ordinal))
            {
                return ToolExecutionResult.ConfirmationRequired(
                    Explanation(refreshed),
                    refreshed.Target!,
                    refreshed.Fingerprint!,
                    ConfirmationFacts(refreshed));
            }

            validation = refreshed;
        }

        var occlusionError = await CoordinateInputValidator.ValidateOcclusionAsync(windowController, validation.Binding, validation.StartX, validation.StartY, validation.EndX, validation.EndY, cancellationToken).ConfigureAwait(false);
        if (occlusionError is not null)
        {
            return ToolExecutionResult.Blocked(occlusionError);
        }

        try
        {
            var visualObservation = await _visualVerifier.ObserveAsync(validation.EndX, validation.EndY, cancellation => inputController.DragAsync(new CursorDrag(validation.StartX, validation.StartY, validation.EndX, validation.EndY, validation.Button), cancellation), cancellationToken).ConfigureAwait(false);
            var position = await inputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
            if (!Near(position, validation.EndX, validation.EndY))
            {
                var failureDetail = string.IsNullOrWhiteSpace(visualObservation.Detail) ? null : visualObservation.Detail;
                failureDetail += await CoordinateInputValidator.PostInjectionFocusEvidenceAsync(windowController, validation.Binding, cancellationToken).ConfigureAwait(false);
                return ToolExecutionResult.Failed($"Drag from {validation.StartX},{validation.StartY} to {validation.EndX},{validation.EndY} was requested, but the cursor is now at {position.X},{position.Y}; verify the application because partial drag/drop effects may already exist.", failureDetail);
            }

            var detail = CoordinateInputVisualVerifier.AppendObservation(
                "Native drag injection completed with mouse-button release and final cursor-position verification; the application-visible drag/drop effect cannot be independently verified." + CoordinateInputValidator.VisibilityCaveat(validation.Binding),
                visualObservation);
            detail += await CoordinateInputValidator.PostInjectionFocusEvidenceAsync(windowController, validation.Binding, cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success(
                $"Injected {validation.ButtonText} drag from {validation.StartX},{validation.StartY} to {validation.EndX},{validation.EndY}.",
                detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native cursor drag failed.", ex.Message);
        }
    }

    private async Task<DragValidation> ValidateCoreAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!inputController.IsInputInjectionAvailable)
        {
            return DragValidation.Invalid("Native cursor dragging is unavailable because no supported input-injection backend is available on this platform/session.");
        }

        var start = await CoordinateInputValidator.ValidateAsync(request, windowController, cancellationToken, "start_x", "start_y").ConfigureAwait(false);
        if (start.Error is not null)
        {
            return DragValidation.Invalid("Drag start is invalid: " + start.Error);
        }

        var end = await CoordinateInputValidator.ValidateAsync(request, windowController, cancellationToken, "end_x", "end_y").ConfigureAwait(false);
        if (end.Error is not null)
        {
            return DragValidation.Invalid("Drag end is invalid: " + end.Error);
        }

        if (!string.Equals(start.CanonicalBoundaryEvidence, end.CanonicalBoundaryEvidence, StringComparison.Ordinal))
        {
            return DragValidation.Invalid("The verified coordinate boundary changed while validating drag endpoints; approval was not created.");
        }

        if (start.X == end.X && start.Y == end.Y)
        {
            return DragValidation.Invalid("Cursor drag start and end must differ.");
        }

        var buttonText = (request.Intent.Arguments.TryGetValue("button", out var rawButton) ? rawButton?.ToString() ?? "left" : "left").Trim().ToLowerInvariant();
        var button = buttonText switch
        {
            "left" => CursorButton.Left,
            "right" => CursorButton.Right,
            "middle" => CursorButton.Middle,
            _ => (CursorButton?)null,
        };
        if (button is null)
        {
            return DragValidation.Invalid("Drag button must be left, right or middle.");
        }

        var target = $"{start.X},{start.Y} -> {end.X},{end.Y}; {buttonText}; {start.BoundaryEvidence}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "drag_cursor|" + start.X.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + start.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + end.X.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + end.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + buttonText
            + "|start_boundary=" + start.CanonicalBoundaryEvidence
            + "|end_boundary=" + end.CanonicalBoundaryEvidence
            + VisualVerificationFingerprintPart(end.X, end.Y))));
        return new DragValidation(start.X, start.Y, end.X, end.Y, button.Value, buttonText, target, fingerprint, start.Binding, null);
    }

    private string Explanation(DragValidation validation)
    {
        var binding = validation.Binding is null ? string.Empty : " inside the approved window geometry";
        var activation = validation.Binding is null ? string.Empty : " The bound window will be activated before injection.";
        var visual = _visualVerifier.IsCaptureAvailableFor(validation.EndX, validation.EndY) ? CoordinateInputVisualVerifier.ConsentDisclosure : string.Empty;
        return $"A real {validation.ButtonText}-button drag from {validation.StartX},{validation.StartY} to {validation.EndX},{validation.EndY}{binding} can select, move, reorder or drop whatever is under those coordinates.{activation} Confirmation is bound to the exact endpoints, button and current window geometry when a window binding is present." + visual;
    }

    private string VisualVerificationFingerprintPart(int x, int y) =>
        "|visual_verification=" + (_visualVerifier.IsCaptureAvailableFor(x, y) ? "capture-disclosed" : "unavailable");

    private ToolConfirmationFacts ConfirmationFacts(DragValidation validation) =>
        new(
            validation.Target,
            null,
            null,
            null,
            null,
            true,
            "Будет введено реальное перетаскивание указателя между точными координатами; оно может выделить, переместить, переупорядочить или сбросить содержимое в другом приложении.",
            "Отмена до инъекции не начинает перетаскивание; после начала Artas пытается гарантированно отпустить кнопку, но уже введённое частичное перетаскивание автоматически не откатывается.",
            InputInjection: true)
        {
            LocalVisualVerification = _visualVerifier.IsCaptureAvailableFor(validation.EndX, validation.EndY),
        };

    private static bool Near(CursorPosition position, int x, int y) =>
        Math.Abs(position.X - x) <= 2 && Math.Abs(position.Y - y) <= 2;

    private sealed record DragValidation(int StartX, int StartY, int EndX, int EndY, CursorButton Button, string ButtonText, string? Target, string? Fingerprint, CoordinateInputValidator.WindowBindingEvidence? Binding, string? Error)
    {
        public static DragValidation Invalid(string error) => new(0, 0, 0, 0, CursorButton.Left, string.Empty, null, null, null, error);
    }
}
