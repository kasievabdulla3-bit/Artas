using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class TypeTextToolAction(IWindowController windowController, IInputController inputController, IForegroundWindowTracker? foregroundTracker = null) : WindowInputToolActionBase(windowController, inputController, foregroundTracker)
{
    private const int MaxTypeChars = 4000;

    public override ToolDefinition Definition { get; } = new("type_text", "Type bounded visible text into an explicitly matched native window after activation verification.", ToolRiskLevel.LocalMutation, false, false, true);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryValidateText(request, out var error))
        {
            return ToolValidationResult.Blocked(error!);
        }

        var resolution = await ResolveWindowAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolValidationResult.Blocked(resolution.Error!);
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            var text = request.Intent.Arguments["text"]?.ToString()!;
            return ToolValidationResult.RequiresConfirmation(
                "Автономный план хочет ввести текст в другое окно. Подтверждение привязано к точному окну и полному тексту; одобрение плана само по себе не разрешает ввод.",
                ExactTarget(resolution.Window, text),
                Fingerprint(text, resolution.Window));
        }

        return ToolValidationResult.Allowed($"{resolution.Window.Id}: {resolution.Window.Title}");
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryValidateText(request, out var validationError))
        {
            return ToolExecutionResult.Blocked(validationError!);
        }

        var text = request.Intent.Arguments["text"]?.ToString()!;
        var resolution = await ResolveWindowAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolExecutionResult.Blocked(resolution.Error!);
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            var fingerprint = Fingerprint(text, resolution.Window);
            if (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal))
            {
                return ToolExecutionResult.ConfirmationRequired(
                    "Автономный план хочет ввести текст в другое окно. Подтверждение привязано к точному окну и полному тексту; одобрение плана само по себе не разрешает ввод.",
                    ExactTarget(resolution.Window, text),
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
            await InputController.TypeTextAsync(text, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось ввести текст нативными клавишами.", ex.Message);
        }

        var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
        if (!await TargetStillFocusedAsync(resolution.Window, cancellationToken).ConfigureAwait(false))
        {
            return ToolExecutionResult.Failed($"Text injection into '{title}' cannot be guaranteed because focus changed during input; verify the result before retrying.");
        }

        return ToolExecutionResult.Success($"Введено {text.Length} символов в окно: {title}", "Native keystroke injection completed and focus remained on the target; application-visible text content cannot be independently verified.");
    }

    private static string Fingerprint(string text, WindowInfo window) =>
        WindowTargetResolver.OperationFingerprint("type_text|" + text.Length + "|" + text, window);

    private static string ExactTarget(WindowInfo window, string text) =>
        $"{window.Id}: {ExternalTextSanitizer.SanitizeSingleLine(window.Title, 160)}; {text.Length} символов: «{ExternalTextSanitizer.SanitizeSingleLine(text, MaxTypeChars)}»";

    private static bool TryValidateText(ToolExecutionRequest request, out string? error)
    {
        error = null;
        var text = request.Intent.Arguments.TryGetValue("text", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        if (text.Length == 0 || text.Length > MaxTypeChars)
        {
            error = $"Text must contain 1-{MaxTypeChars} characters.";
            return false;
        }

        if (text.Any(char.IsControl))
        {
            error = "Control characters are not typed literally: newlines can submit forms and tab can move focus. Paste multiline text explicitly instead.";
            return false;
        }

        return true;
    }
}
