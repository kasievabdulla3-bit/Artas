using System.Collections.Concurrent;
using System.Text.Json;
using Artas.Core.Clipboard;
using Artas.Presentation.Services;

namespace Artas.Engine;

// The engine only talks to its parent over inherited pipes. No listener or shared command files.
// Model callbacks and command continuations share one synchronization context, as in the GUI.
internal sealed class DesktopChannel : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<Action> work = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> requests = new();
    private int sequence;
    private volatile bool closed;

    public override SynchronizationContext CreateCopy() => this;

    public override void Post(SendOrPostCallback d, object? state)
    {
        if (closed) return;
        try { work.Add(() => d(state)); }
        catch (InvalidOperationException) when (closed) { }
    }

    public void Write(object payload)
    {
        if (closed) return;
        try { Console.WriteLine(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web)); }
        catch (IOException) { closed = true; }
    }

    public void Notify(string name) => Write(new { type = "window", name });

    public async Task<JsonElement> RequestAsync(string name, object options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref sequence);
        var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests[id] = pending;
        try
        {
            Write(new { type = "request", name, options, id });
            return await pending.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally { requests.TryRemove(id, out _); }
    }

    private void Read(DesktopSession session)
    {
        try
        {
            while (!closed && Console.ReadLine() is { } line)
            {
                if (line.Length is 0 or > 2_500_000) continue;
                using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 12 });
                var data = doc.RootElement.Clone();
                if (data.TryGetProperty("response", out var response))
                {
                    if (requests.TryGetValue(response.GetInt32(), out var pending))
                        pending.TrySetResult(data.GetProperty("value"));
                    continue;
                }
                if (data.GetProperty("action").GetString() == "exit") break;
                Post(_ => session.Receive(data), null);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        finally { Post(_ => closed = true, null); }
    }

    public void Run(DesktopSession session)
    {
        _ = Task.Factory.StartNew(() => Read(session), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        while (!closed)
        {
            if (work.TryTake(out var task, session.Delay)) task();
            session.Flush();
        }
    }

    public void Dispose()
    {
        closed = true;
        foreach (var reply in requests.Values) reply.TrySetCanceled();
        work.Dispose();
    }
}

internal sealed class DesktopClipboard(DesktopChannel channel) : IClipboardService
{
    public bool IsAvailable(out string? unavailableReason)
    {
        unavailableReason = null;
        return true;
    }

    public async Task<string?> GetTextAsync(CancellationToken cancellationToken) =>
        (await channel.RequestAsync("clipboard.read", new { }, cancellationToken).ConfigureAwait(false)).GetString();

    public async Task SetTextAsync(string text, CancellationToken cancellationToken) =>
        _ = await channel.RequestAsync("clipboard.write", new { text }, cancellationToken).ConfigureAwait(false);
}

internal sealed class DesktopAppearance(DesktopChannel channel) : IAppearanceSettingsController
{
    public void ApplyAppearance(string accent, string gray, string corner, string density) =>
        channel.Write(new { type = "appearance", accent, gray, corner, density });

    public bool TryApplyCustomAccent(string accentHex)
    {
        if (accentHex.Length != 7 || accentHex[0] != '#' || !accentHex.Skip(1).All(Uri.IsHexDigit)) return false;
        channel.Write(new { type = "appearance", accentHex });
        return true;
    }
}
