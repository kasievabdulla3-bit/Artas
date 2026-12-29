using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class TerminateProcessToolAction(IProcessController processController) : IToolAction
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.Ordinal)
    {
        "system", "systemd", "init", "kthreadd", "artas", "artasexe", "dbusdaemon", "sshd",
        "plasmashell", "gnomeshell", "kwinx11", "kwinwayland", "explorer", "explorerexe", "svchost", "svchostexe",
        "winlogon", "csrss", "lsass", "services", "smss", "wininit", "dwm",
    };

    public ToolDefinition Definition { get; } = new("terminate_process", "Close one exact same-user non-critical process gracefully, then force-stop it if it does not exit; autonomous use requires exact confirmation.", ToolRiskLevel.Destructive, false, false, false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Error is not null)
        {
            return ToolValidationResult.Blocked(resolution.Error);
        }

        var process = resolution.Process!;
        var displayName = ExternalTextSanitizer.SanitizeSingleLine(process.Name, 80);
        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed($"{displayName} (PID {process.Pid})");
        }

        return ToolValidationResult.RequiresConfirmation(
            $"Terminating {displayName} (PID {process.Pid}) will be closed and force-terminated only if it does not exit. Unsaved data may be lost. Confirmation is bound to PID, process start time and executable name.",
            $"{displayName} (PID {process.Pid})",
            Fingerprint(process));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var resolution = await ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolution.Error is not null)
        {
            return ToolExecutionResult.Blocked(resolution.Error);
        }

        var process = resolution.Process!;
        var fingerprint = Fingerprint(process);
        if (request.Origin == ToolExecutionOrigin.AutonomousPlan
            && (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal)))
        {
            return ToolExecutionResult.ConfirmationRequired(
                "Process termination requires confirmation bound to the exact PID, process start time and executable name.",
                $"{ExternalTextSanitizer.SanitizeSingleLine(process.Name, 80)} (PID {process.Pid})",
                fingerprint);
        }

        try
        {
            var terminated = await processController.TerminateAsync(process, cancellationToken).ConfigureAwait(false);
            var displayName = ExternalTextSanitizer.SanitizeSingleLine(process.Name, 80);
            return terminated
                ? ToolExecutionResult.Success($"Процесс завершён: {displayName} (PID {process.Pid})")
                : ToolExecutionResult.Failed($"Не удалось завершить {displayName} (PID {process.Pid}) даже после принудительной остановки.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return ToolExecutionResult.Failed("Не удалось безопасно завершить процесс.", ex.Message);
        }
    }

    private async Task<(ProcessIdentity? Process, string? Error)> ResolveAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!processController.IsProcessControlAvailable)
        {
            return (null, "Process termination is unavailable because no supported same-user process controller is available on this platform.");
        }

        var query = (request.Intent.Arguments.TryGetValue("name", out var raw) ? raw?.ToString() : null)?.Trim() ?? string.Empty;
        var normalizedQuery = NormalizeProcessName(query);
        var normalizedQueries = Artas.Execution.Applications.ApplicationCatalog.QueryCandidates(query).Select(NormalizeProcessName).Where(item => item.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
        if (normalizedQuery.Length < 2 && !int.TryParse(query, out _))
        {
            return (null, "Specify a process name or PID containing at least two characters.");
        }

        IReadOnlyList<ProcessIdentity> processes;
        try
        {
            processes = await processController.ListProcessesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }

        var candidates = int.TryParse(query, out var numericPid)
            ? processes.Where(p => p.Pid == numericPid).ToArray()
            : processes.Where(p =>
            {
                var normalized = NormalizeProcessName(p.Name);
                return normalizedQueries.Any(candidate => normalized == candidate || normalized.Contains(candidate, StringComparison.Ordinal) || candidate.Contains(normalized, StringComparison.Ordinal));
            }).ToArray();
        if (!int.TryParse(query, out _))
        {
            var exact = candidates.Where(p => NormalizeProcessName(p.Name) == normalizedQuery).ToArray();
            if (exact.Length != 0)
            {
                candidates = exact;
            }
        }

        if (candidates.Length == 0)
        {
            return (null, $"No matching user process was found for '{ExternalTextSanitizer.SanitizeSingleLine(query, 80)}'.");
        }

        ProcessIdentity process;
        if (candidates.Length > 1)
        {
            var sharedName = candidates.Select(static p => NormalizeProcessName(p.Name)).Distinct(StringComparer.Ordinal).ToArray();
            if (sharedName.Length != 1)
            {
                var labels = string.Join(", ", candidates.OrderBy(static p => p.Pid).Take(4).Select(p => $"{ExternalTextSanitizer.SanitizeSingleLine(p.Name, 40)} (PID {p.Pid})"));
                return (null, $"Process name is ambiguous; candidates include {labels}. Use the exact PID after manual verification.");
            }

            process = candidates.OrderBy(static p => p.StartTimeTicks).ThenBy(static p => p.Pid).First();
        }
        else
        {
            process = candidates[0];
        }
        var protection = ProtectedReason(processController, process, processes);
        return protection is null ? (process, null) : (null, "Refused: " + protection);
    }

    private static string? ProtectedReason(IProcessController processController, ProcessIdentity process, IReadOnlyList<ProcessIdentity> processes)
    {
        if (process.Pid <= 1)
        {
            return "critical system process";
        }

        var normalized = NormalizeProcessName(process.Name);
        if (ProtectedNames.Contains(normalized))
        {
            return "critical system, desktop-shell or Artas process";
        }

        if (!processController.IsOwnedByCurrentUser(process))
        {
            return "process belongs to another user or its owner cannot be proven";
        }

        var current = Environment.ProcessId;
        if (process.Pid == current)
        {
            return "current Artas process";
        }

        var byPid = processes.ToDictionary(static p => p.Pid);
        for (var depth = 0; depth < 64 && byPid.TryGetValue(current, out var parent); depth++)
        {
            if (parent.ParentPid == process.Pid)
            {
                return "process is an ancestor of the running Artas process";
            }

            current = parent.ParentPid;
            if (current <= 1)
            {
                break;
            }
        }

        return null;
    }

    private static string NormalizeProcessName(string name)
    {
        var leaf = name.Split('/', '\\').Last().Trim().ToLowerInvariant();
        if (leaf.EndsWith(".exe", StringComparison.Ordinal))
        {
            leaf = leaf[..^4];
        }

        return Regex.Replace(leaf, @"[^\w]+", string.Empty, RegexOptions.CultureInvariant);
    }

    private static string Fingerprint(ProcessIdentity process) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "terminate_process|" + process.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + process.StartTimeTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "|" + process.Name)));
}
