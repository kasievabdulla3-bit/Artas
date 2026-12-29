using System.ComponentModel;
using System.Text.Json;
using Artas.Engine.Services;
using Artas.Presentation.ViewModels;

namespace Artas.Engine;

internal sealed class DesktopSession : IDisposable
{
    private readonly DesktopChannel channel;
    private readonly DesktopBridge bridge;
    private readonly MainWindowViewModel vm;
    private readonly ApplicationVisibilityState visible;
    private readonly IslandSensors sensors = new();
    private readonly PlaybackMeter playback = new();
    private volatile bool changed = true;
    private bool monitor;
    private long revision, nextState, nextMeter;
    private PixelRect screen;
    private (int, int?, uint?, bool)? previous;

    public DesktopSession(DesktopChannel channel, MainWindowViewModel vm, DesktopContext host, ApplicationVisibilityState visible)
    {
        this.vm = vm;
        this.channel = channel;
        this.visible = visible;
        bridge = host.Connect(vm);
        host.Invalidate = () => changed = true;
        vm.PropertyChanged += OnChange;
    }

    private void OnChange(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.ConfirmationText) or nameof(MainWindowViewModel.IsConfirmationRequired)
            or nameof(MainWindowViewModel.OperatorConfirmation)) Interlocked.Increment(ref revision);
        changed = true;
    }

    internal int Delay => monitor ? 20 : changed ? 33 : 125;

    internal void Flush()
    {
        var now = Environment.TickCount64;
        if (changed && now >= nextState)
        {
            changed = false;
            nextState = now + 35;
            bridge.Checkpoint();
            channel.Write(new { type = "state", state = bridge.State(revision) });
        }
        if (now < nextMeter) return;
        nextMeter = now + (monitor ? 24 : 160);
        var level = playback.Sample(monitor && vm.CompanionEnabled);
        if (!vm.CompanionEnabled) return;
        sensors.Sample(now / 1000d);
        var full = screen.Width > 0 && IslandSensors.Fullscreen(screen);
        var reading = (level, sensors.Cpu, sensors.Ram, full);
        if (reading == previous) return;
        previous = reading;
        channel.Write(new { type = "meter", level, sensors.Cpu, sensors.Ram, full });
    }

    internal async void Receive(JsonElement data)
    {
        var id = 0;
        var refresh = false;
        try
        {
            var action = data.GetProperty("action").GetString();
            if (action == "visibility")
            {
                visible.IsWindowVisible = data.GetProperty("visible").GetBoolean();
                vm.IsCompanionWindowActive = data.GetProperty("island").GetBoolean();
                return;
            }
            if (action == "monitor")
            {
                monitor = data.GetProperty("music").GetBoolean();
                screen = new(data.GetProperty("x").GetInt32(),data.GetProperty("y").GetInt32(),
                    data.GetProperty("width").GetInt32(),data.GetProperty("height").GetInt32());
                nextMeter = 0;
                previous = null;
                return;
            }
            id = data.GetProperty("requestId").GetInt32();
            refresh = action is not ("terminal.read" or "terminal.write" or "terminal.resize" or "dictation.ack" or "choices" or "chats");
            var value = await bridge.RunAsync(action, data, revision);
            channel.Write(new { type = "reply", id, value });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var error = ex switch
            {
                Artas.Core.Errors.ArtasException or InvalidOperationException => ex.Message,
                OperationCanceledException => "Действие отменено.",
                _ => "Artas не смог выполнить действие. Проверьте состояние приложения."
            };
            channel.Write(new { type = "reply", id, error });
        }
        finally { if (refresh) changed = true; }
    }

    public void Dispose()
    {
        vm.IsApplicationExitRequested = true;
        vm.PropertyChanged -= OnChange;
        playback.Dispose();
        bridge.Checkpoint();
    }
}
