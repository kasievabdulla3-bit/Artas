using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Input;

namespace Artas.Execution.Tools;

public sealed class PressKeysToolAction(IWindowController windowController, IInputController inputController, IForegroundWindowTracker? foregroundTracker = null) : WindowInputToolActionBase(windowController, inputController, foregroundTracker)
{
    public override ToolDefinition Definition { get; } = new("press_keys", "Press one canonical keyboard chord in an explicitly matched native window after activation verification.", ToolRiskLevel.LocalMutation, false, false, true);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadChord(request, out var keys, out var error))
        {
            return ToolValidationResult.Blocked(error!);
        }

        var canonical = string.Join('+', keys);
        if (IsGlobalShortcut(request))
        {
            if (!InputController.IsInputInjectionAvailable)
            {
                return ToolValidationResult.Blocked("Native input injection is unavailable in this desktop session.");
            }

            if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
            {
                return ToolValidationResult.RequiresConfirmation(
                    "Автономный план хочет ввести глобальное сочетание клавиш вне конкретного окна.",
                    "global: " + canonical,
                    "press_keys_global|" + canonical);
            }

            return ToolValidationResult.Allowed("global: " + canonical);
        }

        var resolution = await ResolveWindowAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolValidationResult.Blocked(resolution.Error!);
        }

        var risky = KeyboardChordParser.IsRisky(keys);
        var autonomous = request.Origin == ToolExecutionOrigin.AutonomousPlan;
        if (!autonomous)
        {
            return ToolValidationResult.Allowed($"{resolution.Window.Id}: {resolution.Window.Title}; {canonical}");
        }

        var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
        var explanation = risky
            ? $"The chord {canonical} can close windows, change focus, lock workflow state, or invoke destructive application UI in '{title}'. Confirmation is bound to the exact window and canonical chord."
            : $"Автономный план хочет нажать {canonical} в другом окне. Даже обычная клавиша может отправить форму или изменить документ; одобрение плана само по себе не разрешает ввод.";
        return ToolValidationResult.RequiresConfirmation(
            explanation,
            $"{resolution.Window.Id}: {title}; {canonical}",
            WindowTargetResolver.OperationFingerprint("press_keys:" + canonical, resolution.Window));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadChord(request, out var keys, out var chordError))
        {
            return ToolExecutionResult.Blocked(chordError!);
        }

        if (IsGlobalShortcut(request))
        {
            var globalCanonical = string.Join('+', keys);
            if (request.Origin == ToolExecutionOrigin.AutonomousPlan
                && (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, "press_keys_global|" + globalCanonical, StringComparison.Ordinal)))
            {
                return ToolExecutionResult.ConfirmationRequired(
                    "Автономный план хочет ввести глобальное сочетание клавиш вне конкретного окна.",
                    "global: " + globalCanonical,
                    "press_keys_global|" + globalCanonical);
            }

            try
            {
                await InputController.PressKeysAsync(keys, cancellationToken).ConfigureAwait(false);
                return ToolExecutionResult.Success("Нажато глобальное сочетание: " + globalCanonical);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return ToolExecutionResult.Cancelled();
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
                return ToolExecutionResult.Failed("Не удалось нажать глобальное сочетание клавиш.", ex.Message);
            }
        }

        var resolution = await ResolveWindowAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolExecutionResult.Blocked(resolution.Error!);
        }

        var risky = KeyboardChordParser.IsRisky(keys);
        var autonomous = request.Origin == ToolExecutionOrigin.AutonomousPlan;
        var canonical = string.Join('+', keys);
        if (autonomous)
        {
            var fingerprint = WindowTargetResolver.OperationFingerprint("press_keys:" + canonical, resolution.Window);
            if (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal))
            {
                var exactTitle = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
                var explanation = risky
                    ? $"The chord {canonical} can close windows, change focus, lock workflow state, or invoke destructive application UI in '{exactTitle}'. Confirmation is bound to the exact window and canonical chord."
                    : $"Автономный план хочет нажать {canonical} в другом окне. Даже обычная клавиша может отправить форму или изменить документ; одобрение плана само по себе не разрешает ввод.";
                return ToolExecutionResult.ConfirmationRequired(
                    explanation,
                    $"{resolution.Window.Id}: {exactTitle}; {canonical}",
                    fingerprint);
            }
        }

        var activationError = await ActivateForInputAsync(resolution.Window, cancellationToken).ConfigureAwait(false);
        if (activationError is not null)
        {
            return ToolExecutionResult.Failed(activationError);
        }

        try
        {
            await InputController.PressKeysAsync(keys, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось нажать клавиши.", ex.Message);
        }

        var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
        var focusRemained = await TargetStillFocusedAsync(resolution.Window, cancellationToken).ConfigureAwait(false);
        var detail = focusRemained
            ? "Native key injection completed after target activation and focus remained on the target; application-specific effects cannot be independently verified."
            : "Native key injection completed after target activation. Focus changed or the target window closed afterward, which may be the legitimate effect of the chord or may indicate focus theft; application-specific effects cannot be independently verified.";
        return ToolExecutionResult.Success($"Нажато {canonical} в окне: {title}", detail);
    }

    private static bool IsGlobalShortcut(ToolExecutionRequest request) =>
        request.Intent.Arguments.TryGetValue("global", out var raw) && raw is bool global && global;

    private static bool TryReadChord(ToolExecutionRequest request, out IReadOnlyList<string> keys, out string? error)
    {
        var specification = request.Intent.Arguments.TryGetValue("keys", out var raw) ? raw?.ToString() : null;
        return KeyboardChordParser.TryParse(specification, out keys, out error);
    }
}
