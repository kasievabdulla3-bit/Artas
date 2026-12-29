using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artas.Core.Models;

public sealed class RuntimeReasoningSettings
{
    public const string DeepSeekChatModel = "deepseek-chat";
    public const string DeepSeekReasonerModel = "deepseek-reasoner";

    private volatile RuntimeReasoningSettingsSnapshot _snapshot;
    private volatile bool _apiOnlyEnabled;

    public RuntimeReasoningSettings(JsonObject settings)
    {
        _snapshot = FromSettings(settings);
    }

    public RuntimeReasoningSettingsSnapshot Snapshot => _snapshot;

    public bool ApiOnlyEnabled => _apiOnlyEnabled;

    public event EventHandler? Changed;

    public void SetApiOnly(bool enabled)
    {
        if (_apiOnlyEnabled == enabled)
        {
            return;
        }

        _apiOnlyEnabled = enabled;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static RuntimeReasoningSettingsSnapshot FromSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new RuntimeReasoningSettingsSnapshot(
            ReadBoolean(settings, "enable_thinking", fallback: false),
            ReadBoolean(settings, "deepseek_enabled", fallback: true),
            NormalizeDeepSeekModel(ReadString(settings, "deepseek_model")));
    }

    public void Update(RuntimeReasoningSettingsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!IsValidDeepSeekModel(snapshot.DeepSeekModel))
        {
            throw new ArgumentOutOfRangeException(nameof(snapshot), "DeepSeek model must be an exact supported model identifier.");
        }

        _snapshot = snapshot;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public static bool IsValidDeepSeekModel(string? model) =>
        string.Equals(model, DeepSeekChatModel, StringComparison.Ordinal)
        || string.Equals(model, DeepSeekReasonerModel, StringComparison.Ordinal);

    private static string NormalizeDeepSeekModel(string? model) =>
        string.Equals(model, DeepSeekReasonerModel, StringComparison.Ordinal) ? DeepSeekReasonerModel : DeepSeekChatModel;

    private static string ReadString(JsonObject settings, string key) =>
        settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() == JsonValueKind.String && node.AsValue().TryGetValue<string>(out var value)
            ? value.Trim()
            : string.Empty;

    private static bool ReadBoolean(JsonObject settings, string key, bool fallback) =>
        settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? node.GetValue<bool>()
            : fallback;
}
