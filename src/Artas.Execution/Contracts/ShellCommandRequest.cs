namespace Artas.Execution.Contracts;

public sealed record ShellCommandRequest(
    string TrustedRootPath,
    ShellKind Shell,
    string Command,
    TimeSpan Timeout,
    bool UserApproved);
