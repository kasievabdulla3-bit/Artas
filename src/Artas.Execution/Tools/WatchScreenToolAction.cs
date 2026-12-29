using System.Globalization;
using Artas.Automation.Contracts;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class WatchScreenToolAction(ISemanticScreenContextProvider screenContextProvider) : IToolAction
{
    private const int DefaultSeconds = 30;
    private const int MaxSeconds = 120;
    private const int MaxEvents = 60;

    public ToolDefinition Definition { get; } = new("watch_screen", "Watch semantic accessibility changes in the active external window for a bounded time. Local only; no pixels, files, network, or continuous invisible background mode.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var duration = ReadDuration(request);
        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return Task.FromResult(ToolValidationResult.Allowed(duration + " seconds"));
        }

        return Task.FromResult(ToolValidationResult.RequiresConfirmation(
            $"Автономный план хочет наблюдать semantic UI в активном внешнем окне {duration} секунд. Данные останутся локальными, но это может включать видимый текст приложения.",
            "watch_screen:" + duration,
            "watch_screen|" + duration));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var duration = ReadDuration(request);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(duration);
        var events = new List<string>();
        ScreenSemanticSnapshot? previous = null;
        var scans = 0;
        var failures = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScreenSemanticSnapshot snapshot;
            try
            {
                snapshot = await screenContextProvider.CaptureAsync(40, cancellationToken).ConfigureAwait(false);
                scans++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
            {
                failures++;
                if (events.Count < MaxEvents)
                {
                    events.Add("scan unavailable: " + ExternalTextSanitizer.SanitizeSingleLine(ex.Message, 120));
                }

                await DelayBeforeNextScan(deadline, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (previous is null)
            {
                events.Add(snapshot.Available
                    ? "started: " + Title(snapshot) + "; elements=" + snapshot.Elements.Count.ToString(CultureInfo.InvariantCulture)
                    : "started without visible external UI: " + ExternalTextSanitizer.SanitizeSingleLine(snapshot.Diagnostic ?? "unknown", 120));
            }
            else
            {
                AddDiff(events, previous, snapshot);
            }

            previous = snapshot;
            await DelayBeforeNextScan(deadline, cancellationToken).ConfigureAwait(false);
        }

        if (previous is null)
        {
            return ToolExecutionResult.Failed("Не удалось получить ни одного semantic screen snapshot за отведённое время.");
        }

        var changes = Math.Max(0, events.Count - 1);
        var summary = $"Live screen watch finished: {scans} scans, {changes} semantic changes" + (failures == 0 ? string.Empty : $", {failures} scan failures") + ". Local accessibility observation only; no pixels or external transmission.";
        return ToolExecutionResult.Success(summary, string.Join('\n', events.Take(MaxEvents)));
    }

    private static void AddDiff(List<string> events, ScreenSemanticSnapshot before, ScreenSemanticSnapshot after)
    {
        if (events.Count >= MaxEvents)
        {
            return;
        }

        if (!after.Available)
        {
            if (before.Available)
            {
                events.Add("external UI became unavailable: " + ExternalTextSanitizer.SanitizeSingleLine(after.Diagnostic ?? "unknown", 120));
            }

            return;
        }

        if (!before.Available)
        {
            events.Add("external UI appeared: " + Title(after));
            return;
        }

        if (!string.Equals(before.WindowTitle, after.WindowTitle, StringComparison.Ordinal))
        {
            events.Add("window changed: " + Title(before) + " -> " + Title(after));
        }

        var oldKeys = before.Elements.Select(Key).ToHashSet(StringComparer.Ordinal);
        var newKeys = after.Elements.Select(Key).ToHashSet(StringComparer.Ordinal);
        var added = after.Elements.Where(element => !oldKeys.Contains(Key(element))).Select(element => Label(element)).Distinct(StringComparer.Ordinal).Take(4).ToArray();
        var removed = before.Elements.Where(element => !newKeys.Contains(Key(element))).Select(element => Label(element)).Distinct(StringComparer.Ordinal).Take(4).ToArray();
        if (added.Length != 0)
        {
            events.Add("appeared: " + string.Join(", ", added));
        }

        if (removed.Length != 0)
        {
            events.Add("disappeared: " + string.Join(", ", removed));
        }
    }

    private static string Key(ScreenSemanticElement element) => element.Role + "\n" + element.Name;

    private static string Label(ScreenSemanticElement element) =>
        element.Role + " «" + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(element.Name), 80) + "»";

    private static string Title(ScreenSemanticSnapshot snapshot) =>
        "«" + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(snapshot.WindowTitle ?? "untitled"), 120) + "»";

    private static async Task DelayBeforeNextScan(DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var remaining = deadline - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
    }

    private static int ReadDuration(ToolExecutionRequest request)
    {
        var raw = request.Intent.Arguments.TryGetValue("duration_seconds", out var value) ? value?.ToString() : null;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? Math.Clamp(seconds, 3, MaxSeconds)
            : DefaultSeconds;
    }
}
