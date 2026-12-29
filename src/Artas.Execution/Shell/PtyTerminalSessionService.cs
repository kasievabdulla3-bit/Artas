using System.Collections.Concurrent;
using System.Security.Cryptography;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Execution.Contracts;
using Porta.Pty;

namespace Artas.Execution.Shell;

public abstract class PtyTerminalSessionService : ITerminalSessionService, IDisposable
{
    private readonly ConcurrentDictionary<string, TerminalSession> sessions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim startGate = new(1, 1);
    private bool disposed;

    public abstract bool IsAvailable(ShellKind shell, out string? unavailableReason);

    public async Task<TerminalSessionSnapshot> StartAsync(TerminalSessionStartRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ValidateDimensions(request.Columns, request.Rows);
        if (!IsAvailable(request.Shell, out var unavailableReason))
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Interactive trusted terminal is unavailable: " + unavailableReason);
        }

        await startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await StartCoreAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            startGate.Release();
        }
    }

    private async Task<TerminalSessionSnapshot> StartCoreAsync(TerminalSessionStartRequest request, CancellationToken cancellationToken)
    {
        if (sessions.Count >= TerminalSessionLimits.MaxRetainedSessions)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Interactive trusted terminals are limited to " + TerminalSessionLimits.MaxRetainedSessions + " retained sessions; close completed terminals before starting more.");
        }

        var activeSessions = sessions.Values.Count(session => session.Status is TerminalSessionStatus.Running or TerminalSessionStatus.Failed);
        if (activeSessions >= TerminalSessionLimits.MaxActiveSessions)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Interactive trusted terminals are limited to " + TerminalSessionLimits.MaxActiveSessions + " active sessions.");
        }

        var root = TrustedRoot.Create(request.TrustedRootPath);
        ValidateStart(root, request);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        TerminalSession? session = null;
        try
        {
            var launch = await SpawnAsync(root, request, cancellationToken).ConfigureAwait(false);
            session = new TerminalSession(id, root.FullPath, request.Shell, request.Columns, request.Rows, launch.Connection, launch.Cleanup);
            if (!sessions.TryAdd(id, session))
            {
                session.Dispose();
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Interactive terminal session id collision.");
            }

            session.StartOutputPump();
            return session.GetSnapshot();
        }
        catch
        {
            session?.Dispose();
            throw;
        }
    }

    public TerminalSessionSnapshot? GetSnapshot(string sessionId) =>
        sessions.TryGetValue(sessionId, out var session) ? session.GetSnapshot() : null;

    public async Task<TerminalSessionReadResult> ReadAsync(string sessionId, long afterSequence, int maxBytes, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (afterSequence < 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Terminal output sequence must be non-negative.");
        }

        if (maxBytes is < 1 or > TerminalSessionLimits.MaxReadBytes)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Terminal read size must be 1–" + TerminalSessionLimits.MaxReadBytes + " bytes.");
        }

        var session = RequireSession(sessionId);
        var boundedWait = wait <= TimeSpan.Zero ? TimeSpan.Zero : wait > TerminalSessionLimits.MaxReadWait ? TerminalSessionLimits.MaxReadWait : wait;
        var deadline = DateTimeOffset.UtcNow + boundedWait;
        while (true)
        {
            var change = session.ChangeTask;
            var result = session.Read(afterSequence, maxBytes);
            var snapshot = result.Snapshot;
            if (result.Output.Length != 0
                || snapshot.Status != TerminalSessionStatus.Running
                || afterSequence < snapshot.OldestOutputSequence
                || boundedWait == TimeSpan.Zero)
            {
                return result;
            }

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return result;
            }

            try
            {
                await change.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return session.Read(afterSequence, maxBytes);
            }
        }
    }

    public async Task<bool> WriteAsync(string sessionId, ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        if (input.Length > TerminalSessionLimits.MaxInputBytes)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Terminal input is limited to " + TerminalSessionLimits.MaxInputBytes + " bytes per write.");
        }

        var session = RequireSession(sessionId);
        if (session.Status != TerminalSessionStatus.Running || input.Length == 0)
        {
            return false;
        }

        try
        {
            await session.WriteAsync(input, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }

        return session.Status == TerminalSessionStatus.Running;
    }

    public TerminalSessionSnapshot? Resize(string sessionId, int columns, int rows)
    {
        ValidateDimensions(columns, rows);
        if (!sessions.TryGetValue(sessionId, out var session) || session.Status != TerminalSessionStatus.Running)
        {
            return null;
        }

        try
        {
            session.Resize(columns, rows);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }

        return session.GetSnapshot();
    }

    public async Task<TerminalSessionSnapshot?> StopAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (!sessions.TryGetValue(sessionId, out var session))
        {
            return null;
        }

        session.RequestStop();
        try
        {
            await session.WaitForShutdownAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }

        return session.GetSnapshot();
    }

    public bool Close(string sessionId)
    {
        if (!sessions.TryRemove(sessionId, out var session))
        {
            return false;
        }

        session.Dispose();
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var session in sessions.Values)
        {
            session.Dispose();
        }

        sessions.Clear();
        startGate.Dispose();
        GC.SuppressFinalize(this);
    }

    private TerminalSession RequireSession(string sessionId) =>
        sessions.TryGetValue(sessionId, out var session)
            ? session
            : throw new ArtasException(ArtasErrorCode.InvalidInput, "Interactive terminal session was not found.");

    private static void ValidateDimensions(int columns, int rows)
    {
        if (columns is < TerminalSessionLimits.MinColumns or > TerminalSessionLimits.MaxColumns || rows is < TerminalSessionLimits.MinRows or > TerminalSessionLimits.MaxRows)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Terminal dimensions must be " + TerminalSessionLimits.MinColumns + "–" + TerminalSessionLimits.MaxColumns + " columns and " + TerminalSessionLimits.MinRows + "–" + TerminalSessionLimits.MaxRows + " rows.");
        }
    }


    protected virtual void ValidateStart(TrustedRoot root, TerminalSessionStartRequest request)
    {
    }

    protected abstract Task<PtyTerminalLaunch> SpawnAsync(TrustedRoot root, TerminalSessionStartRequest request, CancellationToken cancellationToken);

    protected sealed record PtyTerminalLaunch(IPtyConnection Connection, Action? Cleanup);

    private sealed class TerminalSession : IDisposable
    {
        private const int OutputCapacity = 256 * 1024;
        private readonly object sync = new();
        private readonly byte[] outputRing = new byte[OutputCapacity];
        private readonly IPtyConnection connection;
        private readonly Action? cleanup;
        private readonly SemaphoreSlim writeGate = new(1, 1);
        private int outputStart;
        private int outputLength;
        private long nextOutputSequence;
        private TaskCompletionSource<bool> changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? outputPump;
        private Task? killTask;
        private bool stopRequested;
        private bool disposed;
        private int layoutCleanupPerformed;
        private TerminalSessionStatus status = TerminalSessionStatus.Running;
        private int? exitCode;
        private string? stateDetail;

        public TerminalSession(string id, string trustedRootPath, ShellKind shell, int columns, int rows, IPtyConnection connection, Action? cleanup)
        {
            Id = id;
            TrustedRootPath = trustedRootPath;
            Shell = shell;
            Columns = columns;
            Rows = rows;
            this.connection = connection;
            this.cleanup = cleanup;
        }

        public string Id { get; }

        public string TrustedRootPath { get; }

        public ShellKind Shell { get; }

        public int Columns { get; private set; }

        public int Rows { get; private set; }

        public TerminalSessionStatus Status
        {
            get
            {
                lock (sync)
                {
                    return status;
                }
            }
        }

        public Task ChangeTask
        {
            get
            {
                lock (sync)
                {
                    return changed.Task;
                }
            }
        }

        public void StartOutputPump()
        {
            // ConPTY can keep its output pipe open until the connection is disposed.
            // EOF alone therefore cannot signal that the shell has exited.
            connection.ProcessExited += (sender, args) => _ = DrainOnExitAsync(args.ExitCode);
            outputPump = Task.Run(PumpOutputAsync);
            if (connection.WaitForExit(0))
            {
                _ = DrainOnExitAsync(connection.ExitCode);
            }
        }

        private async Task DrainOnExitAsync(int code)
        {
            // Let the reader consume bytes already in the pipe before publishing
            // the final sequence. A normal EOF wins this race on other platforms.
            while (true)
            {
                long before;
                lock (sync) before = nextOutputSequence;
                await Task.Delay(150).ConfigureAwait(false);
                lock (sync)
                {
                    if (disposed || status != TerminalSessionStatus.Running) return;
                    if (before != nextOutputSequence) continue;
                    drained.TrySetResult();
                    exitCode = code;
                    status = stopRequested ? TerminalSessionStatus.Stopped : TerminalSessionStatus.Exited;
                    stateDetail = stopRequested ? "Stopped by user." : null;
                    PublishChangeLocked();
                    return;
                }
            }
        }

        public TerminalSessionSnapshot GetSnapshot()
        {
            lock (sync)
            {
                var oldest = nextOutputSequence - outputLength;
                return new TerminalSessionSnapshot(Id, TrustedRootPath, Shell, Columns, Rows, status, exitCode, oldest, nextOutputSequence, oldest, stateDetail);
            }
        }

        public TerminalSessionReadResult Read(long afterSequence, int maxBytes)
        {
            lock (sync)
            {
                var oldest = nextOutputSequence - outputLength;
                var first = Math.Max(afterSequence, oldest);
                var available = first > nextOutputSequence ? 0 : nextOutputSequence - first;
                var count = (int)Math.Min(maxBytes, available);
                var output = new byte[count];
                var offset = (int)(first - oldest);
                for (var index = 0; index < count; index++)
                {
                    output[index] = outputRing[(outputStart + offset + index) % OutputCapacity];
                }

                var snapshot = new TerminalSessionSnapshot(Id, TrustedRootPath, Shell, Columns, Rows, status, exitCode, oldest, nextOutputSequence, oldest, stateDetail);
                return new TerminalSessionReadResult(snapshot, output, first, first + count);
            }
        }

        public async Task WriteAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
        {
            await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Status != TerminalSessionStatus.Running)
                {
                    return;
                }

                await connection.WriterStream.WriteAsync(input, cancellationToken).ConfigureAwait(false);
                await connection.WriterStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                MarkFailed("Terminal input pipe closed.");
            }
            finally
            {
                writeGate.Release();
            }
        }

        public void Resize(int columns, int rows)
        {
            connection.Resize(columns, rows);
            lock (sync)
            {
                Columns = columns;
                Rows = rows;
                PublishChangeLocked();
            }
        }

        public void RequestStop()
        {
            lock (sync)
            {
                if (status is TerminalSessionStatus.Exited or TerminalSessionStatus.Stopped)
                {
                    return;
                }

                stopRequested = true;
                stateDetail = "Stop requested.";
                PublishChangeLocked();
            }

            try
            {
                killTask ??= connection.KillAsync(entireProcessTree: true, grace: TimeSpan.FromMilliseconds(250));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                MarkFailed("Terminal process could not be stopped cleanly.");
            }
        }

        public async Task WaitForShutdownAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            var pump = outputPump is { } reader ? Task.WhenAny(reader, drained.Task) : null;
            var kill = killTask;
            if (pump is null && kill is null)
            {
                return;
            }

            Task[] tasks = pump is null ? [kill!] : kill is null ? [pump] : [pump, kill];
            await Task.WhenAll(tasks).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            RequestStop();
            connection.Dispose();
            CleanupResources();
            writeGate.Dispose();
        }

        private async Task PumpOutputAsync()
        {
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    var read = await connection.ReaderStream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    AppendOutput(buffer, read);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                if (!stopRequested)
                {
                    MarkFailed("Terminal output pipe closed unexpectedly: " + ExternalTextSanitizer.SanitizeSingleLine(ex.Message, 240));
                }
            }

            bool exited;
            try
            {
                exited = connection.WaitForExit(500);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                exited = false;
            }

            lock (sync)
            {
                if (status == TerminalSessionStatus.Running)
                {
                    if (exited)
                    {
                        exitCode = connection.ExitCode;
                        status = stopRequested ? TerminalSessionStatus.Stopped : TerminalSessionStatus.Exited;
                        stateDetail = stopRequested ? "Stopped by user." : null;
                    }
                    else
                    {
                        status = TerminalSessionStatus.Failed;
                        stateDetail = "Terminal output closed before process exit was confirmed.";
                    }

                    PublishChangeLocked();
                }
            }

            CleanupResources();
        }

        private void CleanupResources()
        {
            if (Interlocked.Exchange(ref layoutCleanupPerformed, 1) != 0)
            {
                return;
            }

            cleanup?.Invoke();
        }

        private void AppendOutput(byte[] buffer, int count)
        {
            lock (sync)
            {
                var sourceOffset = 0;
                var remaining = count;
                while (remaining > 0)
                {
                    var writeOffset = (int)(nextOutputSequence % OutputCapacity);
                    var chunk = Math.Min(remaining, OutputCapacity - writeOffset);
                    Array.Copy(buffer, sourceOffset, outputRing, writeOffset, chunk);
                    sourceOffset += chunk;
                    remaining -= chunk;
                    nextOutputSequence += chunk;
                    outputLength = Math.Min(OutputCapacity, outputLength + chunk);
                }

                outputStart = (int)((nextOutputSequence - outputLength) % OutputCapacity);
                PublishChangeLocked();
            }
        }

        private void MarkFailed(string detail)
        {
            lock (sync)
            {
                if (status != TerminalSessionStatus.Running)
                {
                    return;
                }

                status = TerminalSessionStatus.Failed;
                stateDetail = detail;
                PublishChangeLocked();
            }
        }

        private void PublishChangeLocked()
        {
            changed.TrySetResult(true);
            changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
