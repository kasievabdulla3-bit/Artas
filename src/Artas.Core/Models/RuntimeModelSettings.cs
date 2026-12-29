using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artas.Core.Models;

public sealed class RuntimeModelSettings
{
    private volatile RuntimeModelSettingsSnapshot _snapshot;

    public RuntimeModelSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _snapshot = FromSettings(settings);
    }

    public RuntimeModelSettingsSnapshot Snapshot => _snapshot;

    public event EventHandler? Changed;

    public void Update(RuntimeModelSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = Normalize(snapshot);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static RuntimeModelSettingsSnapshot FromSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Normalize(new RuntimeModelSettingsSnapshot(
            ReadString(settings, "model_selection_mode"),
            ReadString(settings, "model_path"),
            ReadString(settings, "fast_model_path"),
            ReadBoolean(settings, "fast_model_enabled", fallback: true)));
    }

    private static RuntimeModelSettingsSnapshot Normalize(RuntimeModelSettingsSnapshot snapshot) =>
        new(
            string.Equals(snapshot.SelectionMode, "manual", StringComparison.OrdinalIgnoreCase) ? "manual" : "auto",
            snapshot.ModelPath.Trim(),
            snapshot.FastModelPath.Trim(),
            snapshot.FastModelEnabled);

    private static string ReadString(JsonObject settings, string key) =>
        settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() == JsonValueKind.String && node.AsValue().TryGetValue<string>(out var value)
            ? value.Trim()
            : string.Empty;

    private static bool ReadBoolean(JsonObject settings, string key, bool fallback) =>
        settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? node.GetValue<bool>()
            : fallback;
}
