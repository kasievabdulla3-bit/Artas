using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Appearance;
using Artas.Core.Hotkeys;

namespace Artas.Core.Configuration;

public static class ArtasConfigValidator
{
    public const int SchemaVersion = 2;

    private static readonly Dictionary<string, (long Min, long Max)> IntRanges = new Dictionary<string, (long, long)>
    {
        ["server_port"] = (1024, 65535),
        ["context_size"] = (512, 131072),
        ["gpu_layers"] = (-1, 999),
        ["inference_threads"] = (0, 256),
        ["inference_batch_threads"] = (0, 256),
        ["server_sleep_idle"] = (0, 86400),
        ["server_kill_idle"] = (0, 86400),
        ["server_pressure_kill_idle"] = (0, 86400),
        ["stt_unload_after"] = (0, 86400),
        ["tts_rate"] = (-10, 10),
        ["privacy_max_context_chars"] = (100, 100000),
    };

    private static readonly HashSet<string> BoolKeys = new HashSet<string>
    {
        "kill_only_when_window_hidden", "enable_thinking", "privacy_custom_allow_cloud", "privacy_custom_block_on_secrets", "privacy_custom_redact_secrets",
        "privacy_custom_allow_file_context", "privacy_custom_allow_memory_context", "deepseek_enabled", "tts_enabled", "tts_speak_text", "fish_free", "voice_push_to_talk",
        "voice_ready_sound", "voice_auto_stop", "hide_on_blur", "project_chat_persist", "companion_enabled", "companion_motion_enabled", "sound_cues_enabled", "fast_model_enabled", "runtime_auto_download",
    };

    private static readonly Dictionary<string, bool> RestrictiveBool = new Dictionary<string, bool>
    {
        ["privacy_custom_allow_cloud"] = false,
        ["privacy_custom_block_on_secrets"] = true,
        ["privacy_custom_redact_secrets"] = true,
        ["privacy_custom_allow_file_context"] = false,
        ["privacy_custom_allow_memory_context"] = false,
        ["deepseek_enabled"] = false,
    };

    private static readonly HashSet<string> StringKeys = new HashSet<string>
    {
        "llama_bin_dir", "model_path", "fast_model_path", "deepseek_model", "hotkey_toggle_window", "hotkey_push_to_talk", "stt_model", "stt_device",
        "audio_input_device", "tts_piper_path", "tts_piper_model", "privacy_mode", "model_selection_mode", "ui_accent", "ui_gray", "ui_corner", "ui_density", "ui_custom_accent", "trusted_root_path", "companion_position",
    };

    private static readonly HashSet<string> StringListKeys = new HashSet<string> { "game_dirs" };

    private static readonly Dictionary<string, HashSet<string>> Choices = new Dictionary<string, HashSet<string>>
    {
        ["privacy_mode"] = new HashSet<string> { "local_only", "privacy_first", "hybrid", "custom" },
        ["deepseek_model"] = new HashSet<string> { "deepseek-chat", "deepseek-reasoner" },
        ["stt_device"] = new HashSet<string> { "cpu", "cuda" },
        ["stt_model"] = new HashSet<string> { "auto", "tiny", "base", "small" },
        ["model_selection_mode"] = new HashSet<string> { "auto", "manual" },
        ["ui_accent"] = new HashSet<string> { "system", "neutral", "tomato", "red", "ruby", "crimson", "pink", "plum", "purple", "violet", "iris", "indigo", "blue", "cyan", "teal", "jade", "green", "grass", "bronze", "gold", "orange", "amber", "yellow", "lime", "mint", "sky", "brown", "ember" },
        ["ui_gray"] = new HashSet<string> { "neutral", "slate", "mauve", "sage", "olive", "sand", "warm" },
        ["ui_corner"] = new HashSet<string> { "none", "normal", "large" },
        ["ui_density"] = new HashSet<string> { "compact", "comfortable", "spacious" },
    };

    private static readonly HashSet<string> NonNegativeFloatKeys = new HashSet<string>
    {
        "deepseek_timeout", "deepseek_monthly_cost_limit_usd", "api_monthly_cost_limit_usd", "deepseek_input_cost_per_million", "deepseek_output_cost_per_million", "local_inference_timeout",
    };

    public static JsonObject CreateDefaults() =>
        (JsonObject)JsonNode.Parse("""
        {
          "config_schema_version": 2,
          "llama_bin_dir": "",
          "model_path": "",
          "server_port": 8091,
          "context_size": 8192,
          "gpu_layers": 99,
          "inference_threads": 0,
          "inference_batch_threads": 0,
          "fast_model_enabled": false,
          "fast_model_path": "",
          "runtime_auto_download": true,
          "model_selection_mode": "auto",
          "ui_accent": "violet",
          "ui_gray": "slate",
          "ui_corner": "normal",
          "ui_density": "comfortable",
          "ui_custom_accent": "",
          "companion_enabled": true,
          "companion_motion_enabled": true,
          "sound_cues_enabled": true,
          "companion_position": "",
          "trusted_root_path": "",
          "server_sleep_idle": 20,
          "server_kill_idle": 300,
          "server_pressure_kill_idle": 90,
          "kill_only_when_window_hidden": true,
          "enable_thinking": false,
          "privacy_mode": "hybrid",
          "privacy_max_context_chars": 12000,
          "privacy_custom_allow_cloud": true,
          "privacy_custom_block_on_secrets": true,
          "privacy_custom_redact_secrets": true,
          "privacy_custom_allow_file_context": true,
          "privacy_custom_allow_memory_context": true,
          "deepseek_enabled": true,
          "deepseek_model": "deepseek-chat",
          "deepseek_timeout": 90,
          "local_inference_timeout": 180,
          "deepseek_monthly_token_limit": 200000,
          "deepseek_monthly_cost_limit_usd": 10.0,
          "api_monthly_token_limit": 200000,
          "api_monthly_cost_limit_usd": 10.0,
          "deepseek_input_cost_per_million": 0.56,
          "deepseek_output_cost_per_million": 1.68,
                  "game_dirs": [],
          "hotkey_toggle_window": "ctrl+alt+space",
          "hotkey_push_to_talk": "ctrl+shift+space",
          "stt_model": "auto",
          "stt_device": "cpu",
          "audio_input_device": "",
          "stt_unload_after": 180,
          "tts_enabled": true,
          "fish_free": true,
          "tts_speak_text": true,
          "tts_rate": 0,
          "tts_piper_path": "",
          "tts_piper_model": "",
          "voice_push_to_talk": true,
          "project_chat_persist": false,
          "voice_ready_sound": true,
          "voice_auto_stop": true,
          "hide_on_blur": true
        }
        """)!;

    public static ConfigValidationResult Validate(JsonObject? raw)
    {
        var defaults = CreateDefaults();
        var warnings = new List<string>();
        if (raw is null)
        {
            warnings.Add("configuration root is not an object");
            return new ConfigValidationResult(defaults, warnings);
        }

        foreach (var property in raw)
        {
            if (SecretKeyClassifier.IsSecretKeyName(property.Key))
            {
                warnings.Add("secret-like configuration key omitted");
                continue;
            }

            if (!defaults.ContainsKey(property.Key))
            {
                defaults[property.Key] = property.Value?.DeepClone();
                continue;
            }

            ValidateKnownValue(defaults, property.Key, property.Value, warnings);
        }

        ValidateChoices(defaults, warnings);
        ValidateHotkeys(defaults, warnings);
        ValidateCompanionPosition(defaults, warnings);
        ValidateCustomAccent(defaults, warnings);
        ValidateProviderNumbers(defaults, warnings);
        return new ConfigValidationResult(defaults, warnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
    }

    private static void ValidateKnownValue(JsonObject defaults, string key, JsonNode? value, List<string> warnings)
    {
        if (IntRanges.TryGetValue(key, out var range))
        {
            if (!TryGetInteger(value, out var number))
            {
                warnings.Add(key);
                return;
            }

            var clamped = Math.Clamp(number, range.Min, range.Max);
            if (clamped != number)
            {
                warnings.Add(key);
            }

            defaults[key] = JsonValue.Create(clamped);
            return;
        }

        if (BoolKeys.Contains(key))
        {
            if (value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            {
                defaults[key] = value.DeepClone();
            }
            else
            {
                warnings.Add(key);
                defaults[key] = JsonValue.Create(RestrictiveBool.TryGetValue(key, out var restrictive) ? restrictive : defaults[key]!.GetValue<bool>());
            }

            return;
        }

        if (StringListKeys.Contains(key))
        {
            if (value is JsonArray array)
            {
                var clean = new JsonArray();
                var invalid = false;
                var count = 0;
                foreach (var item in array)
                {
                    if (count >= 100)
                    {
                        invalid = true;
                        break;
                    }

                    if (item?.GetValueKind() == JsonValueKind.String)
                    {
                        var text = item.GetValue<string>();
                        clean.Add(JsonValue.Create(text.Length > 500 ? text[..500] : text));
                        count++;
                    }
                    else
                    {
                        invalid = true;
                    }
                }

                if (invalid)
                {
                    warnings.Add(key);
                }

                defaults[key] = clean;
            }
            else
            {
                warnings.Add(key);
            }

            return;
        }

        if (StringKeys.Contains(key))
        {
            if (value?.GetValueKind() == JsonValueKind.String)
            {
                var text = value.GetValue<string>();
                if (text.Length > 1000)
                {
                    warnings.Add(key);
                    text = text[..1000];
                }

                defaults[key] = JsonValue.Create(text);
            }
            else
            {
                warnings.Add(key);
                if (key == "privacy_mode")
                {
                    defaults[key] = JsonValue.Create("local_only");
                }
            }

            return;
        }

        defaults[key] = value?.DeepClone();
    }

    private static void ValidateChoices(JsonObject config, List<string> warnings)
    {
        foreach (var (key, choices) in Choices)
        {
            if (config[key]?.GetValueKind() == JsonValueKind.String && choices.Contains(config[key]!.GetValue<string>()))
            {
                continue;
            }

            warnings.Add(key);
            config[key] = key == "privacy_mode" ? "local_only" : CreateDefaults()[key]!.DeepClone();
        }
    }

    private static void ValidateHotkeys(JsonObject config, List<string> warnings)
    {
        var defaults = CreateDefaults();
        foreach (var key in new[] { "hotkey_toggle_window", "hotkey_push_to_talk" })
        {
            try
            {
                HotkeySpec.Parse(config[key]?.GetValue<string>() ?? string.Empty);
            }
            catch (FormatException)
            {
                warnings.Add(key);
                config[key] = defaults[key]!.DeepClone();
            }
        }

        try
        {
            if (HotkeysEqual(HotkeySpec.Parse(config["hotkey_toggle_window"]!.GetValue<string>()), HotkeySpec.Parse(config["hotkey_push_to_talk"]!.GetValue<string>())))
            {
                warnings.Add("hotkey_toggle_window");
                warnings.Add("hotkey_push_to_talk");
                config["hotkey_toggle_window"] = defaults["hotkey_toggle_window"]!.DeepClone();
                config["hotkey_push_to_talk"] = defaults["hotkey_push_to_talk"]!.DeepClone();
            }
        }
        catch (FormatException)
        {
        }
    }

    private static bool HotkeysEqual(HotkeySpec left, HotkeySpec right) =>
        left.VirtualKey == right.VirtualKey && left.Modifiers.SetEquals(right.Modifiers);

    private static void ValidateCompanionPosition(JsonObject config, List<string> warnings)
    {
        var text = config["companion_position"]?.GetValue<string>() ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        var parts = text.Split(',');
        var valid = parts.Length == 2
            && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
            && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
            && x is >= -1_000_000 and <= 1_000_000
            && y is >= -1_000_000 and <= 1_000_000;
        if (!valid)
        {
            warnings.Add("companion_position");
            config["companion_position"] = string.Empty;
        }
    }

    private static void ValidateCustomAccent(JsonObject config, List<string> warnings)
    {
        var text = config["ui_custom_accent"]?.GetValue<string>() ?? string.Empty;
        if (!CustomAccentColorText.TryNormalize(text, out var normalized))
        {
            warnings.Add("ui_custom_accent");
            config["ui_custom_accent"] = string.Empty;
            return;
        }

        config["ui_custom_accent"] = normalized;
    }

    private static void ValidateProviderNumbers(JsonObject config, List<string> warnings)
    {
        var providerInvalid = false;
        if (!TryGetDouble(config["deepseek_timeout"], out var timeout) || timeout < 1.0 || timeout > 600.0 || double.IsNaN(timeout) || double.IsInfinity(timeout))
        {
            warnings.Add("deepseek_timeout");
            config["deepseek_timeout"] = JsonValue.Create(1.0);
            providerInvalid = true;
        }
        else
        {
            config["deepseek_timeout"] = JsonValue.Create(timeout);
        }

        foreach (var key in NonNegativeFloatKeys)
        {
            if (key == "deepseek_timeout")
            {
                continue;
            }

            if (!TryGetDouble(config[key], out var number) || number < 0 || double.IsNaN(number) || double.IsInfinity(number))
            {
                warnings.Add(key);
                config[key] = JsonValue.Create(0.0);
                providerInvalid = true;
                continue;
            }

            config[key] = JsonValue.Create(number);
        }

        foreach (var key in new[] { "deepseek_monthly_token_limit", "api_monthly_token_limit" })
        {
            if (!TryGetInteger(config[key], out var tokenLimit) || tokenLimit < 0)
            {
                warnings.Add(key);
                config[key] = JsonValue.Create(0L);
                providerInvalid = true;
                continue;
            }

            config[key] = JsonValue.Create(tokenLimit);
        }

        if (providerInvalid)
        {
            config["deepseek_enabled"] = JsonValue.Create(false);
        }
    }

    private static bool TryGetInteger(JsonNode? node, out long number)
    {
        number = 0;
        if (!TryGetDouble(node, out var floating) || floating % 1 != 0 || floating < long.MinValue || floating > long.MaxValue)
        {
            return false;
        }

        number = Convert.ToInt64(floating, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryGetDouble(JsonNode? node, out double number)
    {
        number = 0;
        if (node?.GetValueKind() != JsonValueKind.Number)
        {
            return false;
        }

        return node.AsValue().TryGetValue(out number);
    }
}
