namespace Artas.Execution.Contracts;

public sealed record TerminalSessionReadResult(
    TerminalSessionSnapshot Snapshot,
    byte[] Output,
    long FirstOutputSequence,
    long NextOutputSequence);
