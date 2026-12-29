using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artas.Core.Hardware;

public static class HardwareSettingsAdapter
{
    public static void ApplyAdaptiveDefaults(JsonObject settings, AdaptiveHardwareProfile profile)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(profile);
        if (ReadInt(settings, "context_size", 0) is 0 or 8192)
        {
            settings["context_size"] = JsonValue.Create(profile.ContextSize);
        }

        if (ReadInt(settings, "gpu_layers", -1) is -1 or 99)
        {
            settings["gpu_layers"] = JsonValue.Create(profile.GpuLayers);
        }

        if (ReadInt(settings, "inference_threads", 0) == 0)
        {
            settings["inference_threads"] = JsonValue.Create(profile.InferenceThreads);
        }

        if (ReadInt(settings, "server_sleep_idle", 0) is 0 or 20)
        {
            settings["server_sleep_idle"] = JsonValue.Create(profile.Tier == "lite" ? 20 : 300);
        }

        if (ReadString(settings, "stt_model") is "" or "auto")
        {
            var sttModel = profile.Tier == "lite" ? "tiny" : "base";
            settings["stt_model"] = JsonValue.Create(sttModel);
        }

        settings["hardware_profile"] = new JsonObject
        {
            ["tier"] = profile.Tier,
            ["context_size"] = ReadInt(settings, "context_size", profile.ContextSize),
            ["gpu_layers"] = ReadInt(settings, "gpu_layers", profile.GpuLayers),
            ["inference_threads"] = ReadInt(settings, "inference_threads", profile.InferenceThreads),
            ["inference_batch_threads"] = ReadInt(settings, "inference_batch_threads", 0),
            ["server_sleep_idle"] = ReadInt(settings, "server_sleep_idle", profile.Tier == "lite" ? 20 : 300),
            ["prefer_cloud_when_permitted"] = profile.PreferCloudWhenPermitted,
            ["reason"] = profile.Reason,
            ["stt_model"] = settings["stt_model"]?.GetValue<string>(),
        };
    }

    private static string ReadString(JsonObject settings, string key) =>
        settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() == JsonValueKind.String && node.AsValue().TryGetValue<string>(out var value)
            ? value.Trim()
            : string.Empty;

    private static int ReadInt(JsonObject settings, string key, int fallback)
    {
        if (!settings.TryGetPropertyValue(key, out var node) || node?.GetValueKind() != JsonValueKind.Number)
        {
            return fallback;
        }

        return node.AsValue().TryGetValue<int>(out var value) ? value : fallback;
    }
}
