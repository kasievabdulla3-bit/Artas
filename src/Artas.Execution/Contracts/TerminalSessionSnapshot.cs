namespace Artas.Execution.Contracts;

public sealed record TerminalSessionSnapshot(
    string Id,
    string TrustedRootPath,
    ShellKind Shell,
    int Columns,
    int Rows,
    TerminalSessionStatus Status,
    int? ExitCode,
    long OldestOutputSequence,
    long NextOutputSequence,
    long DroppedOutputBytes,
    string? StateDetail);
