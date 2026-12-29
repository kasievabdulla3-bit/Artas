using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class PowerControlToolAction : IToolAction
{
    private static readonly HashSet<string> SupportedActions = new(StringComparer.Ordinal) { "shutdown", "restart", "signout", "cancel" };

    public ToolDefinition Definition { get; } = new("power_control", "Shut down, restart or sign out of Windows after exact confirmation; cancellation of a pending shutdown does not need confirmation.", ToolRiskLevel.Destructive, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadAction(request, out var action, out var error))
        {
            return Task.FromResult(ToolValidationResult.Blocked(error!));
        }

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(ToolValidationResult.Blocked("Управление питанием Windows доступно только на Windows."));
        }

        var delaySeconds = ReadDelaySeconds(request);
        return Task.FromResult(action == "cancel"
            ? ToolValidationResult.Allowed("cancel pending Windows shutdown")
            : ToolValidationResult.RequiresConfirmation(
                Explanation(action, delaySeconds),
                Target(action, delaySeconds),
                Fingerprint(action, delaySeconds),
                new ToolConfirmationFacts(Target(action, delaySeconds), null, null, null, null, null, "Компьютер выполнит выбранное системное действие; несохранённые данные могут быть потеряны.", "Отмена не меняет состояние питания.")));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadAction(request, out var action, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        if (!OperatingSystem.IsWindows())
        {
            return ToolExecutionResult.Blocked("Управление питанием Windows доступно только на Windows.");
        }

        var delaySeconds = ReadDelaySeconds(request);
        var fingerprint = Fingerprint(action, delaySeconds);
        if (action != "cancel" && (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal)))
        {
            return ToolExecutionResult.ConfirmationRequired(Explanation(action, delaySeconds), Target(action, delaySeconds), fingerprint);
        }

        try
        {
            var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            if (!File.Exists(executable))
            {
                return ToolExecutionResult.Failed("Системная утилита shutdown.exe не найдена.");
            }

            string[] arguments = action switch
            {
                "shutdown" => ["/s", "/t", delaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                "restart" => ["/r", "/t", delaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                "signout" => ["/l"],
                _ => ["/a"],
            };
            using var process = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, Arguments = string.Join(' ', arguments) });
            if (process is null)
            {
                return ToolExecutionResult.Failed("Windows не запустила системное действие питания.");
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                return ToolExecutionResult.Failed("Windows отклонила системное действие питания с кодом " + process.ExitCode + ".");
            }

            return action switch
            {
                "shutdown" => ToolExecutionResult.Success("Компьютер выключится через " + DescribeDelay(delaySeconds) + ". Скажите «отмени выключение», если нужно отменить."),
                "restart" => ToolExecutionResult.Success("Компьютер перезагрузится через " + DescribeDelay(delaySeconds) + ". Скажите «отмени выключение», если нужно отменить."),
                "signout" => ToolExecutionResult.Success("Выполняется выход из системы Windows."),
                _ => ToolExecutionResult.Success("Запланированное выключение или перезагрузка отменены, если они были активны."),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return ToolExecutionResult.Failed("Не удалось выполнить системное действие питания.", ex.Message);
        }
    }

    private static bool TryReadAction(ToolExecutionRequest request, out string action, out string? error)
    {
        action = (request.Intent.Arguments.TryGetValue("action", out var raw) ? raw?.ToString() : null)?.Trim().ToLowerInvariant() ?? string.Empty;
        if (SupportedActions.Contains(action))
        {
            error = null;
            return true;
        }

        error = "Действие питания должно быть shutdown, restart, signout или cancel.";
        return false;
    }

    private static int ReadDelaySeconds(ToolExecutionRequest request)
    {
        if (request.Intent.Arguments.TryGetValue("delay_seconds", out var raw) && raw is int requested)
        {
            return Math.Clamp(requested, 0, 86400);
        }

        return 15;
    }

    private static string Target(string action, int delaySeconds) => action + (action is "shutdown" or "restart" ? "|" + delaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty);

    private static string Explanation(string action, int delaySeconds) => action switch
    {
        "shutdown" => "Компьютер будет выключен через " + DescribeDelay(delaySeconds) + ". Несохранённые данные могут быть потеряны.",
        "restart" => "Компьютер будет перезагружен через " + DescribeDelay(delaySeconds) + ". Несохранённые данные могут быть потеряны.",
        _ => "Будет выполнен выход из системы Windows. Несохранённые данные могут быть потеряны.",
    };

    private static string DescribeDelay(int seconds) => seconds switch
    {
        < 60 => seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " секунд",
        < 3600 => (seconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture) + " минут",
        _ => (seconds / 3600).ToString(System.Globalization.CultureInfo.InvariantCulture) + " часов",
    };

    private static string Fingerprint(string action, int delaySeconds) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("power_control|" + Target(action, delaySeconds))));
}
