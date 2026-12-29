namespace Artas.Execution.Contracts;

public sealed record SandboxedShellResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut);
