using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;

namespace Artas.Engine;

// Read just the scalar output peak on a worker. No capture stream, samples or track metadata.
internal sealed class PlaybackMeter : IDisposable
{
    private CancellationTokenSource? active;
    private volatile int peak;
    public int Sample(bool enabled)
    {
        if (!OperatingSystem.IsWindows() || !enabled)
        {
            if (active != null) Dispose();
            return 0;
        }
        if (active == null)
        {
            var source = active = new CancellationTokenSource();
            var token = source.Token;
            _ = Task.Run(() => OperatingSystem.IsWindows() ? MonitorAsync(token) : Task.CompletedTask);
        }
        return peak;
    }

    [SupportedOSPlatform("windows")]
    private async Task MonitorAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var devices = new MMDeviceEnumerator();
                    if (!devices.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device))
                    {
                        peak = 0;
                        await Task.Delay(4000, token).ConfigureAwait(false);
                        continue;
                    }
                    using var output = device;
                    var meter = output.AudioMeterInformation;
                    // Rebind after an output device switch, even when the previous endpoint remains connected.
                    var until = Environment.TickCount64 + 6000;
                    while (Environment.TickCount64 < until)
                    {
                        token.ThrowIfCancellationRequested();
                        var level = meter.MasterPeakValue;
                        peak = level > .001f ? Math.Clamp((int)(Math.Sqrt(level) * 140), 1, 100) : 0;
                        await Task.Delay(45, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or
                    NotSupportedException or ExternalException or IOException)
                {
                    peak = 0;
                    await Task.Delay(4000, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        active?.Cancel();
        active?.Dispose();
        active = null;
        peak = 0;
    }
}
