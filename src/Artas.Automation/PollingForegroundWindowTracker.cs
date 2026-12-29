using Artas.Automation.Contracts;

namespace Artas.Automation;

public sealed class PollingForegroundWindowTracker(IWindowManager windowManager, int ownProcessId) : IForegroundWindowTracker, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan FailureInterval = TimeSpan.FromMilliseconds(2000);
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();
    private Task? _loop;
    private volatile WindowInfo? _lastExternalWindow;
    private volatile string? _unavailableReason;

    public WindowInfo? LastExternalWindow => _lastExternalWindow;

    public string? UnavailableReason => _unavailableReason;

    public void Start()
    {
        lock (_gate)
        {
            _loop ??= Task.Run(LoopAsync);
        }
    }

    private async Task LoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            var delay = PollInterval;
            try
            {
                var windows = await windowManager.ListWindowsAsync(_stopping.Token).ConfigureAwait(false);
                var active = SelectExternalActive(windows, ownProcessId);
                if (active is not null)
                {
                    _lastExternalWindow = active;
                }

                _unavailableReason = null;
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
                _unavailableReason = ex.Message;
                delay = FailureInterval;
            }

            try
            {
                await Task.Delay(delay, _stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal static WindowInfo? SelectExternalActive(IEnumerable<WindowInfo> windows, int ownProcessId) =>
        windows.FirstOrDefault(window => window.IsActive && window.ProcessId != ownProcessId);

    public void Dispose()
    {
        _stopping.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }

        _stopping.Dispose();
    }
}
