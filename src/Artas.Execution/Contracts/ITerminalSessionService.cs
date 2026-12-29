namespace Artas.Execution.Contracts;

public interface ITerminalSessionService
{
    bool IsAvailable(ShellKind shell, out string? unavailableReason);

    Task<TerminalSessionSnapshot> StartAsync(TerminalSessionStartRequest request, CancellationToken cancellationToken);

    TerminalSessionSnapshot? GetSnapshot(string sessionId);

    Task<TerminalSessionReadResult> ReadAsync(string sessionId, long afterSequence, int maxBytes, TimeSpan wait, CancellationToken cancellationToken);

    Task<bool> WriteAsync(string sessionId, ReadOnlyMemory<byte> input, CancellationToken cancellationToken);

    TerminalSessionSnapshot? Resize(string sessionId, int columns, int rows);

    Task<TerminalSessionSnapshot?> StopAsync(string sessionId, CancellationToken cancellationToken);

    bool Close(string sessionId);
}
