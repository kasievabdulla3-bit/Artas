using System.IO.Pipes;

namespace Artas.Infrastructure.Instance;

public sealed class InstanceActivationServer : IDisposable
{
    private static readonly byte[] Acknowledgement = "ok\n"u8.ToArray();
    private readonly string _pipeName;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _connectionTasksGate = new();
    private readonly List<Task> _connectionTasks = [];
    private Task[]? _listeners;
    private int _started;
    private const int ListenerCount = 1;

    public InstanceActivationServer(string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        if (pipeName.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new ArgumentException("Activation pipe name must not contain path separators.", nameof(pipeName));
        }

        _pipeName = pipeName;
    }

    public event EventHandler? ActivationRequested;

    public void Start()
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            return;
        }

        _listeners = Enumerable.Range(0, ListenerCount).Select(_ => ListenAsync()).ToArray();
    }

    private async Task ListenAsync()
    {
        var failureDelayMilliseconds = 100;
        while (!_shutdown.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                // Create the first pipe before Start returns, even under thread-pool pressure.
                var waiting = pipe.WaitForConnectionAsync(_shutdown.Token);
                if (waiting.IsCompletedSuccessfully) await Task.Yield();
                await waiting.ConfigureAwait(false);
                if (_shutdown.IsCancellationRequested)
                {
                    continue;
                }

                failureDelayMilliseconds = 100;
                TrackConnectionTask(RespondAndDisposeAsync(pipe));
                pipe = null;
                try
                {
                    ActivationRequested?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
                {
                }
            }
            catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException)
            {
                if (_shutdown.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await Task.Delay(failureDelayMilliseconds, _shutdown.Token).ConfigureAwait(false);
                    failureDelayMilliseconds = Math.Min(failureDelayMilliseconds * 2, 2000);
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    break;
                }
            }
            finally
            {
                pipe?.Dispose();
            }
        }
    }

    private static async Task RespondAndDisposeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe.ConfigureAwait(false))
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await pipe.WriteAsync(Acknowledgement, timeout.Token).ConfigureAwait(false);
                await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
                if (OperatingSystem.IsWindows())
                {
                    pipe.WaitForPipeDrain();
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or TimeoutException or NotSupportedException)
            {
            }
        }
    }

    private void TrackConnectionTask(Task task)
    {
        lock (_connectionTasksGate)
        {
            _connectionTasks.Add(task);
        }

        _ = task.ContinueWith(completed =>
        {
            lock (_connectionTasksGate)
            {
                _connectionTasks.Remove(completed);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        if (Volatile.Read(ref _started) == 1)
        {
            TryPokeListeners();
        }

        try
        {
            if (_listeners is not null)
            {
                Task.WaitAll(_listeners, TimeSpan.FromSeconds(1));
            }
        }
        catch (AggregateException)
        {
        }

        Task[] pending;
        lock (_connectionTasksGate)
        {
            pending = _connectionTasks.ToArray();
        }

        try
        {
            Task.WaitAll(pending, TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }

        _shutdown.Dispose();
    }

    private void TryPokeListeners()
    {
        for (var index = 0; index < ListenerCount; index++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                client.Connect(50);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or NotSupportedException or PlatformNotSupportedException or ObjectDisposedException)
            {
            }
        }
    }
}
