namespace Artas.Execution;

public sealed class LiveControlModeState : IDisposable
{
    public const int MaxSeconds = 600;
    private readonly object _gate = new();
    private DateTimeOffset _enabledUntilUtc;
    private CancellationTokenSource? _session;
    private bool _fixedDeadline;

    public void Dispose() => Disable();

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                if (_enabledUntilUtc <= DateTimeOffset.UtcNow)
                {
                    _enabledUntilUtc = DateTimeOffset.MinValue;
                    return false;
                }

                return true;
            }
        }
    }

    public DateTimeOffset? EnabledUntilUtc
    {
        get
        {
            lock (_gate)
            {
                return IsEnabled ? _enabledUntilUtc : null;
            }
        }
    }

    public void Enable(int? seconds = null)
    {
        if (seconds is < 1 or > MaxSeconds) throw new ArgumentOutOfRangeException(nameof(seconds));
        CancellationTokenSource? previous;
        lock (_gate)
        {
            previous = _session;
            var duration = TimeSpan.FromSeconds(seconds ?? MaxSeconds);
            _fixedDeadline = seconds.HasValue;
            _enabledUntilUtc = DateTimeOffset.UtcNow.Add(duration);
            _session = new CancellationTokenSource(duration);
        }
        previous?.Cancel();
        previous?.Dispose();
    }

    public CancellationToken Acquire()
    {
        lock (_gate)
        {
            if (!IsEnabled || _session is null || _session.IsCancellationRequested) return new CancellationToken(true);
            if (!_fixedDeadline)
            {
                _enabledUntilUtc = DateTimeOffset.UtcNow.AddSeconds(MaxSeconds);
                _session.CancelAfter(TimeSpan.FromSeconds(MaxSeconds));
            }
            return _session.Token;
        }
    }

    public void Disable()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            _enabledUntilUtc = DateTimeOffset.MinValue;
            previous = _session;
            _session = null;
        }
        previous?.Cancel();
        previous?.Dispose();
    }
}
