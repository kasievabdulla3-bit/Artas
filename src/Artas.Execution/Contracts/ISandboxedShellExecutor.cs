namespace Artas.Execution.Contracts;

public interface ISandboxedShellExecutor
{
    bool IsAvailable(ShellKind shell, out string? unavailableReason);

    string? ValidateProjectContainment(string trustedRootPath);

    Task<SandboxedShellResult> ExecuteAsync(ShellCommandRequest request, CancellationToken cancellationToken);
}
