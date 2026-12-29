using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CloseWindowToolAction(IWindowController windowController, IForegroundWindowTracker foregroundTracker) : IToolAction
{
    public ToolDefinition Definition { get; } = new("close_window", "Close one unambiguously matched native window; autonomous use requires exact confirmation because unsaved application data may be lost.", ToolRiskLevel.Destructive, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (IsApplicationClose(request))
        {
            if (request.Origin == ToolExecutionOrigin.AutonomousPlan)
            {
                return ToolValidationResult.Blocked("Closing every window of an application is not available to autonomous plans in one step.");
            }

            var matches = await FindApplicationMatchesAsync(request, cancellationToken).ConfigureAwait(false);
            return matches.Length == 0
                ? ToolValidationResult.Blocked("Окна этого приложения не найдены.")
                : ToolValidationResult.Allowed("application windows: " + matches.Length);
        }

        var resolution = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolValidationResult.Blocked(resolution.Error!);
        }

        var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed($"{resolution.Window.Id}: {title}");
        }

        return ToolValidationResult.RequiresConfirmation(
            $"Закрытие '{title}' может потерять несохранённые данные приложения. Подтверждение привязано к точному окну.",
            $"{resolution.Window.Id}: {title}",
            WindowTargetResolver.OperationFingerprint("close_window", resolution.Window));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (IsApplicationClose(request))
        {
            var matches = await FindApplicationMatchesAsync(request, cancellationToken).ConfigureAwait(false);
            if (matches.Length == 0)
            {
                return ToolExecutionResult.Blocked("Окна этого приложения не найдены.");
            }

            var closedCount = 0;
            var attempted = 0;
            foreach (var window in matches.Take(12))
            {
                cancellationToken.ThrowIfCancellationRequested();
                attempted++;
                try
                {
                    if (await windowController.CloseWindowAsync(window.Id, cancellationToken).ConfigureAwait(false))
                    {
                        closedCount++;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
                {
                }
            }

            return closedCount == attempted
                ? ToolExecutionResult.Success($"Закрыто окон приложения: {closedCount}")
                : ToolExecutionResult.Failed($"Запрос на закрытие выполнен только для {closedCount}/{attempted} окон; приложения могут показывать диалог сохранения.");
        }

        var resolution = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Window is null)
        {
            return ToolExecutionResult.Blocked(resolution.Error!);
        }

        var fingerprint = WindowTargetResolver.OperationFingerprint("close_window", resolution.Window);
        if (request.Origin == ToolExecutionOrigin.AutonomousPlan
            && (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal)))
        {
            var exactTitle = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
            return ToolExecutionResult.ConfirmationRequired(
                $"Закрытие '{exactTitle}' может потерять несохранённые данные приложения. Подтверждение привязано к точному окну.",
                $"{resolution.Window.Id}: {exactTitle}",
                fingerprint);
        }

        try
        {
            var closed = await windowController.CloseWindowAsync(resolution.Window.Id, cancellationToken).ConfigureAwait(false);
            var title = ExternalTextSanitizer.SanitizeSingleLine(resolution.Window.Title, 160);
            return closed
                ? ToolExecutionResult.Success($"Окно закрыто: {title}")
                : ToolExecutionResult.Failed($"Запрос на закрытие отправлен в '{title}', но окно ещё присутствует; приложение может показывать диалог сохранения.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return ToolExecutionResult.Failed("Не удалось закрыть окно Windows.", ex.Message);
        }
    }

    private static bool IsApplicationClose(ToolExecutionRequest request) =>
        request.Intent.Arguments.TryGetValue("application", out var raw) && raw is bool closeApplication && closeApplication;

    private async Task<WindowInfo[]> FindApplicationMatchesAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var title = request.Intent.Arguments.TryGetValue("title", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            return [];
        }

        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            return WindowTargetResolver.FindByTitle(windows, title, out _);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return [];
        }
    }

    private async Task<(WindowInfo? Window, string? Error)> ResolveAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var title = request.Intent.Arguments.TryGetValue("title", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        try
        {
            var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(title))
            {
                return WindowTargetResolver.TryResolveTrackedExternal(foregroundTracker, windows, out var trackedWindow, out var trackedError)
                    ? (trackedWindow, null)
                    : (null, trackedError);
            }

            return WindowTargetResolver.TryResolveByTitle(windows, title, out var window, out var error)
                ? (window, null)
                : (null, error);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            return (null, ex.Message);
        }
    }
}
