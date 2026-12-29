using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Contracts;

namespace Artas.Execution.Tools;

public sealed class RunShellCommandToolAction(IShellCommandGuard guard, ISandboxedShellExecutor executor) : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("run_shell_command", "Run a guarded shell command in the trusted working directory with timeout and bounded output.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        var evaluation = Evaluate(request, root.FullPath);
        if (evaluation.Report.BlockReason != CommandBlockReason.None)
        {
            return Validation(ToolValidationResult.Blocked(FormatExplanation(evaluation.Report), root.FullPath));
        }

        if (!executor.IsAvailable(evaluation.Shell, out var unavailableReason))
        {
            return Validation(ToolValidationResult.Blocked("Trusted shell is unavailable: " + unavailableReason, root.FullPath));
        }

        if (executor.ValidateProjectContainment(root.FullPath) is { } containmentReason)
        {
            return Validation(ToolValidationResult.Blocked(containmentReason, root.FullPath));
        }

        if (evaluation.Report.Risk == CommandRisk.High)
        {
            return Validation(ToolValidationResult.RequiresConfirmation(
                FormatExplanation(evaluation.Report),
                root.FullPath,
                OperationFingerprint($"shell-root:{root.FullPath}", evaluation.Command, evaluation.Shell.ToString())));
        }

        return Validation(ToolValidationResult.Allowed(root.FullPath));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        var evaluation = Evaluate(request, root.FullPath);
        if (evaluation.Report.BlockReason != CommandBlockReason.None)
        {
            return ToolExecutionResult.Blocked(FormatExplanation(evaluation.Report), root.FullPath);
        }

        if (!executor.IsAvailable(evaluation.Shell, out var unavailableReason))
        {
            return ToolExecutionResult.Blocked("Trusted shell is unavailable: " + unavailableReason, root.FullPath);
        }

        if (executor.ValidateProjectContainment(root.FullPath) is { } containmentReason)
        {
            return ToolExecutionResult.Blocked(containmentReason, root.FullPath);
        }

        var result = await executor.ExecuteAsync(new ShellCommandRequest(root.FullPath, evaluation.Shell, evaluation.Command, TimeSpan.FromSeconds(30), request.Approval is not null), cancellationToken).ConfigureAwait(false);
        var output = FormatOutput(result.StandardOutput, result.StandardError);
        if (result.TimedOut)
        {
            return ToolExecutionResult.Failed("Команда превысила лимит времени; процесс был остановлен.", output);
        }

        return result.ExitCode == 0
            ? ToolExecutionResult.Success("Команда выполнена в доверенной рабочей папке.", output)
            : ToolExecutionResult.Failed($"Shell command exited with code {result.ExitCode}.", output);
    }

    private (string Command, ShellKind Shell, CommandGuardReport Report) Evaluate(ToolExecutionRequest request, string trustedRoot)
    {
        var command = RequiredString(request, "command");
        var shell = ParseShell(OptionalString(request, "shell"));
        return (command, shell, guard.Evaluate(new ShellCommandRequest(trustedRoot, shell, command, TimeSpan.FromSeconds(30), request.Approval is not null)));
    }

    private static ShellKind ParseShell(string value) => value.Trim().ToLowerInvariant() switch
    {
        "" => ShellKind.Cmd,
        "powershell" or "pwsh" => ShellKind.PowerShell,
        "cmd" => ShellKind.Cmd,
        _ => ShellKind.Other,
    };

    private static string FormatExplanation(CommandGuardReport report)
    {
        var evidence = report.Evidence.Count == 0 ? string.Empty : " Evidence: " + string.Join("; ", report.Evidence);
        return report.Explanation + evidence;
    }

    private static string? FormatOutput(string stdout, string stderr)
    {
        var output = string.Empty;
        if (!string.IsNullOrWhiteSpace(stdout))
        {
            output += "stdout:\n" + stdout.TrimEnd();
        }

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            output += (output.Length == 0 ? string.Empty : "\n\n") + "stderr:\n" + stderr.TrimEnd();
        }

        return output.Length == 0 ? null : SecretTextRedactor.Redact(output);
    }
}
