using System.Security.Cryptography;
using System.Text;
using Artas.Automation.Contracts;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ScrollCursorToolAction(IInputController inputController, IWindowController windowController, CoordinateInputVisualVerifier? visualVerifier = null) : IToolAction
{
    private const int MaxSteps = 20;
    private readonly CoordinateInputVisualVerifier _visualVerifier = visualVerifier ?? new CoordinateInputVisualVerifier(null);

    public ToolDefinition Definition { get; } = new("scroll_cursor", "Move the native cursor to validated coordinates, optionally bound to an exact native window, and inject a bounded vertical or horizontal scroll.", ToolRiskLevel.LocalMutation, false, false, true);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var validation = await ValidateCoreAsync(request, cancellationToken).ConfigureAwait(false);
        if (validation.Error is not null)
        {
            return ToolValidationResult.Blocked(validation.Error);
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            return ToolValidationResult.RequiresConfirmation(
                Explanation(validation),
                validation.Target!,
                validation.Fingerprint!,
                ConfirmationFacts(validation));
        }

        return ToolValidationResult.Allowed(validation.Target);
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
                return ToolExecutionResult.Failed("The bound window could not be revalidated after activation; no scroll was injected.", refreshed.Error);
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
            await inputController.MoveCursorAsync(validation.X, validation.Y, cancellationToken).ConfigureAwait(false);
            var beforeScroll = await inputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
            if (!Near(beforeScroll, validation.X, validation.Y))
            {
                return ToolExecutionResult.Failed($"Cursor move was requested for {validation.X},{validation.Y}, but the verified position is {beforeScroll.X},{beforeScroll.Y}; no scroll was injected.");
            }

            CoordinateInputVisualVerifier.CoordinateVisualObservation visualObservation;
            if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
            {
                visualObservation = await _visualVerifier.ObserveAsync(validation.X, validation.Y, cancellation => inputController.ScrollAsync(validation.DeltaX, validation.DeltaY, cancellation), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await inputController.ScrollAsync(validation.DeltaX, validation.DeltaY, cancellationToken).ConfigureAwait(false);
                visualObservation = CoordinateInputVisualVerifier.CoordinateVisualObservation.NotAttempted;
            }

            var afterScroll = await inputController.GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
            if (!Near(afterScroll, validation.X, validation.Y))
            {
                var failureDetail = string.IsNullOrWhiteSpace(visualObservation.Detail) ? null : visualObservation.Detail;
                failureDetail += await CoordinateInputValidator.PostInjectionFocusEvidenceAsync(windowController, validation.Binding, cancellationToken).ConfigureAwait(false);
                return ToolExecutionResult.Failed($"Scroll injection at {validation.X},{validation.Y} was requested, but the cursor is now at {afterScroll.X},{afterScroll.Y}; verify the application before retrying.", failureDetail);
            }

            var detail = CoordinateInputVisualVerifier.AppendObservation(
                "Native scroll injection completed after coordinate verification and the cursor remained at the approved point; the application-visible scroll effect cannot be independently verified." + CoordinateInputValidator.VisibilityCaveat(validation.Binding),
                visualObservation);
            detail += await CoordinateInputValidator.PostInjectionFocusEvidenceAsync(windowController, validation.Binding, cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success(
                $"Injected {validation.Steps} {validation.Direction} scroll step(s) at {validation.X},{validation.Y}.",
                detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Native cursor scrolling failed.", ex.Message);
        }
    }

    private async Task<ScrollValidation> ValidateCoreAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!inputController.IsInputInjectionAvailable)
        {
            return ScrollValidation.Invalid("Native cursor scrolling is unavailable because no supported input-injection backend is available on this platform/session.");
        }

        var coordinates = await CoordinateInputValidator.ValidateAsync(request, windowController, cancellationToken).ConfigureAwait(false);
        if (coordinates.Error is not null)
        {
            return ScrollValidation.Invalid(coordinates.Error);
        }

        var directionText = (request.Intent.Arguments.TryGetValue("direction", out var rawDirection) ? rawDirection?.ToString() : null)?.Trim().ToLowerInvariant();
        var direction = directionText switch
        {
            "up" => ScrollDirection.Up,
            "down" => ScrollDirection.Down,
            "left" => ScrollDirection.Left,
            "right" => ScrollDirection.Right,
            _ => (ScrollDirection?)null,
        };
        if (direction is null)
        {
            return ScrollValidation.Invalid("Scroll direction must be exactly up, down, left or right.");
        }

        if (!TryReadSteps(request, out var steps))
        {
            return ScrollValidation.Invalid($"Scroll steps must be an integer from 1 to {MaxSteps}.");
        }

        var (deltaX, deltaY) = direction.Value switch
        {
            ScrollDirection.Up => (0, steps),
            ScrollDirection.Down => (0, -steps),
            ScrollDirection.Left => (-steps, 0),
            _ => (steps, 0),
        };
        var target = $"{coordinates.X},{coordinates.Y}; {directionText} {steps} step(s); {coordinates.BoundaryEvidence}";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "scroll_cursor|" + coordinates.X.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + coordinates.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + directionText
            + "|" + steps.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + coordinates.CanonicalBoundaryEvidence
            + VisualVerificationFingerprintPart(coordinates.X, coordinates.Y))));
        return new ScrollValidation(coordinates.X, coordinates.Y, deltaX, deltaY, directionText!, steps, target, fingerprint, coordinates.Binding, null);
    }

    private static bool TryReadSteps(ToolExecutionRequest request, out int steps)
    {
        steps = 3;
        if (!request.Intent.Arguments.TryGetValue("steps", out var raw) || raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case int integer:
                steps = integer;
                break;
            case long integer when integer is >= int.MinValue and <= int.MaxValue:
                steps = (int)integer;
                break;
            default:
                if (!int.TryParse(raw.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out steps))
                {
                    return false;
                }

                break;
        }

        return steps is >= 1 and <= MaxSteps;
    }

    private string Explanation(ScrollValidation validation)
    {
        var binding = validation.Binding is null ? string.Empty : " Окно будет активировано, а подтверждение также привязано к его текущей геометрии.";
        var visual = _visualVerifier.IsCaptureAvailableFor(validation.X, validation.Y) ? CoordinateInputVisualVerifier.ConsentDisclosure : string.Empty;
        return "Автономный план хочет переместить курсор и прокрутить содержимое под этой точкой. Подтверждение привязано к точным координатам, направлению и числу шагов; одобрение плана само по себе не разрешает ввод." + binding + visual;
    }

    private string VisualVerificationFingerprintPart(int x, int y) =>
        "|visual_verification=" + (_visualVerifier.IsCaptureAvailableFor(x, y) ? "capture-disclosed" : "unavailable");

    private ToolConfirmationFacts ConfirmationFacts(ScrollValidation validation) =>
        new(
            validation.Target,
            null,
            null,
            null,
            null,
            true,
            "В точные координаты будет перемещён реальный курсор и введена прокрутка; приложение может отреагировать загрузкой или изменением состояния, а видимый эффект заранее не гарантирован.",
            "Отмена до инъекции не перемещает курсор и не прокручивает; уже отправленные шаги прокрутки автоматически не откатываются.",
            InputInjection: true)
        {
            LocalVisualVerification = _visualVerifier.IsCaptureAvailableFor(validation.X, validation.Y),
        };

    private static bool Near(CursorPosition position, int x, int y) =>
        Math.Abs(position.X - x) <= 2 && Math.Abs(position.Y - y) <= 2;

    private enum ScrollDirection
    {
        Up,
        Down,
        Left,
        Right,
    }

    private sealed record ScrollValidation(int X, int Y, int DeltaX, int DeltaY, string Direction, int Steps, string? Target, string? Fingerprint, CoordinateInputValidator.WindowBindingEvidence? Binding, string? Error)
    {
        public static ScrollValidation Invalid(string error) => new(0, 0, 0, 0, string.Empty, 0, null, null, null, error);
    }
}
