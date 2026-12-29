namespace Artas.Infrastructure.Instance;

public sealed class ArtasInstanceGuard : IDisposable
{
    private Mutex? _mutex;

    private ArtasInstanceGuard(Mutex mutex) => _mutex = mutex;

    public static ArtasInstanceAcquireResult TryAcquirePrimary(string dataDirectory)
    {
        Mutex? mutex = null;
        try
        {
            var options = new NamedWaitHandleOptions
            {
                CurrentUserOnly = true,
                CurrentSessionOnly = false,
            };
            mutex = new Mutex(true, ArtasInstanceNaming.MutexName(dataDirectory), options, out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return new ArtasInstanceAcquireResult(ArtasInstanceAcquireStatus.AlreadyRunning, null, null);
            }

            return new ArtasInstanceAcquireResult(ArtasInstanceAcquireStatus.Acquired, new ArtasInstanceGuard(mutex), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PlatformNotSupportedException or System.Security.SecurityException or WaitHandleCannotBeOpenedException or ApplicationException)
        {
            mutex?.Dispose();
            return new ArtasInstanceAcquireResult(ArtasInstanceAcquireStatus.Unavailable, null, ex.GetType().Name);
        }
    }

    public void Dispose()
    {
        var mutex = Interlocked.Exchange(ref _mutex, null);
        if (mutex is null)
        {
            return;
        }

        try
        {
            mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
        }

        mutex.Dispose();
    }
}
