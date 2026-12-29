using System.Text;
using Artas.Core.Errors;
using Artas.Execution.Contracts;

namespace Artas.Engine;

internal sealed class DesktopTerminalBridge(ITerminalSessionService sessions)
{
    public object Capability()
    {
        var shells = new[]
        {
            ShellCapability(ShellKind.PowerShell),
            ShellCapability(ShellKind.Cmd),
        };
        return new
        {
            available = shells.Any(shell => shell.available),
            shells,
            manualUserDrivenOnly = true,
            plannerOrOperatorAccess = false,
            windowsConpty = OperatingSystem.IsWindows(),
            filesystemContainment = "none-cwd-only-no-filesystem-jail",
            outputEncoding = "base64-raw-pty-bytes",
            inputEncoding = "utf8-text",
            limits = new
            {
                maxActiveSessions = TerminalSessionLimits.MaxActiveSessions,
                maxRetainedSessions = TerminalSessionLimits.MaxRetainedSessions,
                maxInputBytes = TerminalSessionLimits.MaxInputBytes,
                maxReadBytes = TerminalSessionLimits.MaxReadBytes,
                maxReadWaitMs = (int)TerminalSessionLimits.MaxReadWait.TotalMilliseconds,
                minColumns = TerminalSessionLimits.MinColumns,
                maxColumns = TerminalSessionLimits.MaxColumns,
                minRows = TerminalSessionLimits.MinRows,
                maxRows = TerminalSessionLimits.MaxRows,
            },
        };
    }

    public async Task<object> StartAsync(string trustedRootPath, string shellName, int columns, int rows, CancellationToken cancellationToken)
    {
        using var bounded = BoundedToken(10, cancellationToken);
        try
        {
            var snapshot = await sessions.StartAsync(new TerminalSessionStartRequest(trustedRootPath, ParseShell(shellName), columns, rows), bounded.Token).ConfigureAwait(true);
            return Snapshot(snapshot);
        }
        catch (ArtasException ex)
        {
            throw new InvalidOperationException(ex.UserMessage);
        }
    }

    public object? Snapshot(string sessionId) =>
        sessions.GetSnapshot(sessionId) is { } snapshot ? Snapshot(snapshot) : null;

    public async Task<object> ReadAsync(string sessionId, long afterSequence, int maxBytes, int waitMs, CancellationToken cancellationToken)
    {
        var maxWaitMs = (int)TerminalSessionLimits.MaxReadWait.TotalMilliseconds;
        if (waitMs < 0 || waitMs > maxWaitMs)
        {
            throw new InvalidOperationException("Terminal read wait must be 0–" + maxWaitMs + " ms.");
        }

        using var bounded = BoundedToken(maxWaitMs / 1000 + 2, cancellationToken);
        try
        {
            var result = await sessions.ReadAsync(sessionId, afterSequence, maxBytes, TimeSpan.FromMilliseconds(waitMs), bounded.Token).ConfigureAwait(true);
            return new
            {
                snapshot = Snapshot(result.Snapshot),
                outputBase64 = Convert.ToBase64String(result.Output),
                firstOutputSequence = result.FirstOutputSequence,
                nextOutputSequence = result.NextOutputSequence,
            };
        }
        catch (ArtasException ex)
        {
            throw new InvalidOperationException(ex.UserMessage);
        }
    }

    public async Task<object> WriteAsync(string sessionId, string input, CancellationToken cancellationToken)
    {
        using var bounded = BoundedToken(5, cancellationToken);
        try
        {
            var accepted = await sessions.WriteAsync(sessionId, Encoding.UTF8.GetBytes(input), bounded.Token).ConfigureAwait(true);
            return new
            {
                accepted,
                snapshot = Snapshot(sessionId),
            };
        }
        catch (ArtasException ex)
        {
            throw new InvalidOperationException(ex.UserMessage);
        }
    }

    public object? Resize(string sessionId, int columns, int rows) =>
        sessions.Resize(sessionId, columns, rows) is { } snapshot ? Snapshot(snapshot) : null;

    public async Task<object> StopAsync(string sessionId, CancellationToken cancellationToken)
    {
        using var bounded = BoundedToken(10, cancellationToken);
        var snapshot = await sessions.StopAsync(sessionId, bounded.Token).ConfigureAwait(true);
        return new
        {
            stopped = snapshot is not null,
            snapshot = snapshot is null ? null : Snapshot(snapshot),
        };
    }

    public object Close(string sessionId) => new { closed = sessions.Close(sessionId) };

    private static object Snapshot(TerminalSessionSnapshot snapshot) => new
    {
        id = snapshot.Id,
        trustedRootPath = snapshot.TrustedRootPath,
        shell = snapshot.Shell.ToString().ToLowerInvariant(),
        columns = snapshot.Columns,
        rows = snapshot.Rows,
        status = snapshot.Status.ToString().ToLowerInvariant(),
        exitCode = snapshot.ExitCode,
        oldestOutputSequence = snapshot.OldestOutputSequence,
        nextOutputSequence = snapshot.NextOutputSequence,
        droppedOutputBytes = snapshot.DroppedOutputBytes,
        stateDetail = snapshot.StateDetail,
    };

    private static CancellationTokenSource BoundedToken(int seconds, CancellationToken cancellationToken)
    {
        var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(TimeSpan.FromSeconds(seconds));
        return bounded;
    }

    private ShellCapabilityState ShellCapability(ShellKind shell)
    {
        var available = sessions.IsAvailable(shell, out var unavailableReason);
        return new ShellCapabilityState(shell.ToString().ToLowerInvariant(), available, available ? null : unavailableReason);
    }

    private sealed record ShellCapabilityState(string shell, bool available, string? unavailableReason);

    private static ShellKind ParseShell(string shell) => shell.Trim().ToLowerInvariant() switch
    {
        "powershell" or "pwsh" => ShellKind.PowerShell,
        "cmd" or "cmd.exe" => ShellKind.Cmd,
        _ => throw new InvalidOperationException("Interactive trusted terminal supports only powershell or cmd."),
    };
}
