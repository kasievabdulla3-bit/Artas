using System.Security.Cryptography;
using System.Text;
using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CloseAllWindowsToolAction(IWindowController windowController) : IToolAction
{
    private const int MaxWindows = 30;
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "artas", "explorer", "dwm", "winlogon", "csrss", "lsass", "services", "smss", "wininit",
    };

    public ToolDefinition Definition { get; } = new("close_all_windows", "Close all currently visible application windows except Artas and protected Windows shell processes after exact confirmation.", ToolRiskLevel.Destructive, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var windows = await FindTargetsAsync(cancellationToken).ConfigureAwait(false);
        if (windows.Length == 0)
        {
            return ToolValidationResult.Blocked("Не найдено окон приложений, которые можно безопасно закрыть.");
        }

        return ToolValidationResult.RequiresConfirmation(
            "Будут закрыты все найденные окна приложений (" + windows.Length + "); несохранённые данные могут быть потеряны. Artas и системные окна Windows исключены.",
            Describe(windows),
            Fingerprint(windows),
            new ToolConfirmationFacts(Describe(windows), windows.Select(window => window.Title).Take(8).ToArray(), windows.Length, null, false, true, "Закрытие окон может привести к потере несохранённых данных в приложениях.", "Отмена не закрывает окна."));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var windows = await FindTargetsAsync(cancellationToken).ConfigureAwait(false);
        if (windows.Length == 0)
        {
            return ToolExecutionResult.Blocked("Не найдено окон приложений, которые можно безопасно закрыть.");
        }

        var fingerprint = Fingerprint(windows);
        if (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return ToolExecutionResult.ConfirmationRequired(
                "Будут закрыты все найденные окна приложений (" + windows.Length + "); несохранённые данные могут быть потеряны.",
                Describe(windows),
                fingerprint);
        }

        var closed = 0;
        var attempted = 0;
        foreach (var window in windows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempted++;
            try
            {
                if (await windowController.CloseWindowAsync(window.Id, cancellationToken).ConfigureAwait(false))
                {
                    closed++;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
            }
        }

        return closed == attempted
            ? ToolExecutionResult.Success("Закрыто окон приложений: " + closed + ".")
            : ToolExecutionResult.Failed("Запрос на закрытие выполнен только для " + closed + "/" + attempted + " окон; приложения могут показывать диалог сохранения.");
    }

    private async Task<WindowInfo[]> FindTargetsAsync(CancellationToken cancellationToken)
    {
        var windows = await windowController.ListWindowsAsync(cancellationToken).ConfigureAwait(false);
        var currentPid = Environment.ProcessId;
        return windows
            .Where(window => window.ProcessId != currentPid)
            .Where(window => window.ProcessName is null || !ProtectedProcessNames.Contains(window.ProcessName))
            .Take(MaxWindows)
            .ToArray();
    }

    private static string Describe(IEnumerable<WindowInfo> windows) =>
        string.Join("; ", windows.Select(window => ExternalTextSanitizer.SanitizeSingleLine(window.Title, 60)).Take(8));

    private static string Fingerprint(IEnumerable<WindowInfo> windows)
    {
        var exact = string.Join('|', windows.Select(window => window.Id + ':' + window.ProcessId + ':' + window.Desktop + ':' + window.Title));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("close_all_windows|" + exact)));
    }
}
