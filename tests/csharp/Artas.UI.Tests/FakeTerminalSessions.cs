using Artas.Core.Errors;
using Artas.Execution.Contracts;

namespace Artas.UI.Tests;

internal sealed class FakeTerminalSessions : ITerminalSessionService
{
    private readonly Dictionary<string, TerminalSessionSnapshot> sessions = new(StringComparer.Ordinal);
    public int StartCount { get; private set; }
    public TerminalSessionStartRequest? LastStartRequest { get; private set; }
    public byte[]? LastInput { get; private set; }
    public ArtasException? ReadError { get; set; }

    public bool IsAvailable(ShellKind shell, out string? unavailableReason)
    {
        unavailableReason = shell == ShellKind.Cmd ? "cmd unavailable in test" : null;
        return shell == ShellKind.PowerShell;
    }

    public Task<TerminalSessionSnapshot> StartAsync(TerminalSessionStartRequest request, CancellationToken cancellationToken)
    {
        StartCount++;
        LastStartRequest = request;
        var snapshot = Snapshot("terminal-test", request.TrustedRootPath, request.Shell, request.Columns, request.Rows, TerminalSessionStatus.Running);
        sessions[snapshot.Id] = snapshot;
        return Task.FromResult(snapshot);
    }

    public TerminalSessionSnapshot? GetSnapshot(string sessionId) => sessions.GetValueOrDefault(sessionId);

    public Task<TerminalSessionReadResult> ReadAsync(string sessionId, long afterSequence, int maxBytes, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (ReadError is not null) throw ReadError;
        var snapshot = sessions[sessionId];
        var output = new byte[] { 0x41, 0x1B, 0x5B, 0x33, 0x31, 0x6D };
        return Task.FromResult(new TerminalSessionReadResult(snapshot, output, afterSequence + 1, afterSequence + 1 + output.Length));
    }

    public Task<bool> WriteAsync(string sessionId, ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        LastInput = input.ToArray();
        return Task.FromResult(sessions.ContainsKey(sessionId));
    }

    public TerminalSessionSnapshot? Resize(string sessionId, int columns, int rows) =>
        sessions.TryGetValue(sessionId, out var snapshot)
            ? sessions[sessionId] = snapshot with { Columns = columns, Rows = rows }
            : null;

    public Task<TerminalSessionSnapshot?> StopAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!sessions.TryGetValue(sessionId, out var snapshot)) return Task.FromResult<TerminalSessionSnapshot?>(null);
        var stopped = sessions[sessionId] = snapshot with { Status = TerminalSessionStatus.Stopped };
        return Task.FromResult<TerminalSessionSnapshot?>(stopped);
    }

    public bool Close(string sessionId) => sessions.Remove(sessionId);

    private static TerminalSessionSnapshot Snapshot(string id, string root, ShellKind shell, int columns, int rows, TerminalSessionStatus status) =>
        new(id, root, shell, columns, rows, status, null, 0, 1, 0, null);
}
