using System.Security.Cryptography;
using System.Text;
using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ClickCursorToolAction(IInputController inputController, IWindowController windowController, CoordinateInputVisualVerifier? visualVerifier = null) : IToolAction
{
    private readonly CoordinateInputVisualVerifier _visualVerifier = visualVerifier ?? new CoordinateInputVisualVerifier(null);

    public ToolDefinition Definition { get; } = new("click_cursor", "Move the native cursor to validated coordinates, optionally bound to an exact native window, and inject a click; autonomous use requires exact confirmation.", ToolRiskLevel.Destructive, false, false, true);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var validation = await ValidateAsyncCore(request, cancellationToken).ConfigureAwait(false);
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
        var validation = await ValidateAsyncCore(request, cancellationToken).ConfigureAwait(false);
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

            var refreshed = await ValidateAsyncCore(request, cancellationToken).ConfigureAwait(false);
            if (refreshed.Error is not null)
            {
                return ToolExecutionResult.Failed("The bound window could not be revalidated after activation; no click was injected.", refreshed.Error);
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

        var occlusionError = await CoordinateInputValidator.ValidateOcclusionAsync(windowController, validation.Binding, validation.X, validation.Y, validation.X, validation.Y, cancellationToken).ConfigureAwait(false);
        if (occlusionError is not null)
        {
            return ToolExecutionResult.Blocked(occlusionError);
        }

        try
        {
            var visualObservation = await _visualVerifier.ObserveAsync(validation.X, validation.Y, cancellation => inputController.ClickAsync(new CursorAction(validation.X, validation.Y, validation.Button, validation.DoubleClick), cancellation), cancellationToken).ConfigureAwait(false);
            var position = await inputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
            var positionVerified = Math.Abs(position.X - validation.X) <= 2 && Math.Abs(position.Y - validation.Y) <= 2;
            var detail = positionVerified
                ? "Native move+click injection completed and final cursor position was verified. The semantic application effect of the click cannot be independently verified." + CoordinateInputValidator.VisibilityCaveat(validation.Binding)
                : $"Native click injection completed, but final cursor position is {position.X},{position.Y}; pointer motion may have raced the injection." + CoordinateInputValidator.VisibilityCaveat(validation.Binding);
            detail = CoordinateInputVisualVerifier.AppendObservation(detail, visualObservation);
            detail += await CoordinateInputValidator.PostInjectionFocusEvidenceAsync(windowController, validation.Binding, cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success($"Выполнен {validation.Description} клик в точке {validation.X},{validation.Y}.", detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось выполнить клик курсором.", ex.Message);
        }
    }

    private async Task<ClickValidation> ValidateAsyncCore(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!inputController.IsInputInjectionAvailable)
        {
            return ClickValidation.Invalid("Native cursor clicking is unavailable because no supported input-injection backend is available on this platform/session.");
        }

        CoordinateInputValidator.CoordinateInputValidation coordinates;
        var hasX = request.Intent.Arguments.ContainsKey("x");
        var hasY = request.Intent.Arguments.ContainsKey("y");
        if (!hasX && !hasY)
        {
            try
            {
                var current = await inputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
                coordinates = new CoordinateInputValidator.CoordinateInputValidation(
                    current.X,
                    current.Y,
                    null,
                    "current cursor position",
                    "current_cursor",
                    null,
                    null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
                return ClickValidation.Invalid("Native cursor position is unavailable: " + ex.Message);
            }
        }
        else
        {
            coordinates = await CoordinateInputValidator.ValidateAsync(request, windowController, cancellationToken).ConfigureAwait(false);
        }

        if (coordinates.Error is not null)
        {
            return ClickValidation.Invalid(coordinates.Error);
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
            return ClickValidation.Invalid("Cursor button must be left, right or middle.");
        }

        var doubleClick = request.Intent.Arguments.TryGetValue("double", out var rawDouble) && rawDouble is true or "true" or "True";
        var description = (doubleClick ? "double " : string.Empty) + buttonText;
        var target = $"{coordinates.X},{coordinates.Y}; {description}; {coordinates.BoundaryEvidence}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "click_cursor|" + coordinates.X.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + coordinates.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + description
            + "|" + coordinates.CanonicalBoundaryEvidence
            + VisualVerificationFingerprintPart(coordinates.X, coordinates.Y))));
        return new ClickValidation(coordinates.X, coordinates.Y, button.Value, doubleClick, description, target, fingerprint, coordinates.Binding, null);
    }

    private string VisualVerificationFingerprintPart(int x, int y) =>
        "|visual_verification=" + (_visualVerifier.IsCaptureAvailableFor(x, y) ? "capture-disclosed" : "unavailable");

    private ToolConfirmationFacts ConfirmationFacts(ClickValidation validation) =>
        new(
            validation.Target,
            null,
            null,
            null,
            null,
            true,
            "В точные координаты будет перемещён реальный курсор и введён клик; элемент под ними может выполнить необратимое действие в другом приложении.",
            "Отмена до инъекции не перемещает курсор и не вводит клик; уже отправленный клик автоматически не откатывается.",
            InputInjection: true)
        {
            LocalVisualVerification = _visualVerifier.IsCaptureAvailableFor(validation.X, validation.Y),
        };

    private string Explanation(ClickValidation validation)
    {
        var binding = validation.Binding is null ? string.Empty : " inside the approved window geometry";
        var activation = validation.Binding is null ? string.Empty : " The bound window will be activated before injection.";
        var visual = _visualVerifier.IsCaptureAvailableFor(validation.X, validation.Y) ? CoordinateInputVisualVerifier.ConsentDisclosure : string.Empty;
        return $"A {validation.Description} клик в точке {validation.X},{validation.Y}{binding} can activate any UI element under those coordinates, including irreversible application actions.{activation} Confirmation is bound to the exact coordinates, button, click count and current window geometry when a window binding is present." + visual;
    }

    private sealed record ClickValidation(int X, int Y, CursorButton Button, bool DoubleClick, string Description, string? Target, string? Fingerprint, CoordinateInputValidator.WindowBindingEvidence? Binding, string? Error)
    {
        public static ClickValidation Invalid(string error) => new(0, 0, CursorButton.Left, false, string.Empty, null, null, null, error);
    }
}
