namespace Artas.Execution.Contracts;

public sealed record TerminalSessionStartRequest(string TrustedRootPath, ShellKind Shell, int Columns, int Rows);
