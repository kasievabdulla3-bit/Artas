using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Hardware;

namespace Artas.Core.Models;

public static class ModelSettingsAdapter
{
    public static LocalModelInfo? Apply(JsonObject settings, HardwareSnapshot hardware, AdaptiveHardwareProfile profile, IReadOnlyList<LocalModelInfo> models, bool contextSizeIsFactory = true, bool gpuLayersAreFactory = true, string? runtimeRoot = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(models);

        var rawModelPath = ReadString(settings, "model_path");
        var manualSelection = ReadString(settings, "model_selection_mode") == "manual" || rawModelPath.Length != 0;
        LocalModelInfo? selected = null;
        var selectionReason = string.Empty;
        var fitConfident = false;
        long? budgetMb = null;
        if (rawModelPath.Length != 0)
        {
            selected = FindModel(models, rawModelPath);
            if (selected is not null)
            {
                selectionReason = "модель закреплена пользователем";
                fitConfident = true;
            }
        }

        if (selected is null && !manualSelection)
        {
            var fit = LocalModelSelector.Choose(models, hardware);
            if (fit is not null)
            {
                selected = fit.Model;
                fitConfident = fit.FitConfident;
                budgetMb = fit.BudgetMb;
                selectionReason = fit.FitConfident ? "автовыбор по консервативному бюджету памяти" : "ничего не укладывается в бюджет; выбрана наименее требовательная модель";
            }
        }

        if (string.IsNullOrWhiteSpace(ReadString(settings, "llama_bin_dir")))
        {
            var backend = hardware.Gpus.Count != 0 ? "vulkan" : "cpu";
            settings["llama_bin_dir"] = JsonValue.Create(Path.Combine(runtimeRoot ?? AppContext.BaseDirectory, "llama-bin", backend));
            WriteProfileValue(settings, "runtime_backend_candidate", backend);
            WriteProfileValue(settings, "runtime_backend_note", "candidate only; runtime download and GPU compatibility are not validated yet");
        }

        if (selected is null)
        {
            WriteProfileValue(settings, "available_models", models.Count);
            return null;
        }

        WriteProfileValue(settings, "available_models", models.Count);
        WriteProfileValue(settings, "selected_model", selected.ModelName ?? selected.Name);
        WriteProfileValue(settings, "selected_model_path", selected.Path);
        WriteProfileValue(settings, "model_fit_confident", fitConfident);
        WriteProfileValue(settings, "model_selection_reason", selectionReason);
        if (budgetMb is not null)
        {
            WriteProfileValue(settings, "model_budget_mb", budgetMb.Value);
        }

        if (selected.ParamsB > 0)
        {
            WriteProfileValue(settings, "selected_model_params_b", selected.ParamsB);
        }

        if (!string.IsNullOrWhiteSpace(selected.Quant))
        {
            WriteProfileValue(settings, "selected_model_quant", selected.Quant);
        }

        if (!string.IsNullOrWhiteSpace(selected.Architecture))
        {
            WriteProfileValue(settings, "selected_model_architecture", selected.Architecture);
        }

        if (selected.ContextLength is > 0)
        {
            WriteProfileValue(settings, "selected_model_context_length", selected.ContextLength.Value);
            var currentContext = ReadInt(settings, "context_size", profile.ContextSize);
            if (contextSizeIsFactory)
            {
                var adaptedContext = Math.Max(512, Math.Min(currentContext == 0 ? profile.ContextSize : currentContext, selected.ContextLength.Value));
                settings["context_size"] = JsonValue.Create(adaptedContext);
                WriteProfileValue(settings, "context_size", adaptedContext);
                WriteProfileValue(settings, "context_capped_by_model", adaptedContext < currentContext);
            }
        }

        if (selected.BlockCount is > 0)
        {
            WriteProfileValue(settings, "selected_model_block_count", selected.BlockCount.Value);
        }

        if (selected.SizeMb > 0)
        {
            WriteProfileValue(settings, "selected_model_size_mb", selected.SizeMb);
        }

        WriteProfileValue(settings, "selected_model_moe", selected.Moe);
        WriteProfileValue(settings, "selected_model_active_params_b", selected.Moe ? selected.ActiveParamsB : 0);
        WriteProfileValue(settings, "selected_model_moe_gpu_weight_ratio", selected.Moe ? selected.MoeGpuWeightRatio : 0);
        WriteProfileValue(settings, "selected_model_expert_count", selected.ExpertCount ?? 0);
        WriteProfileValue(settings, "selected_model_expert_used_count", selected.ExpertUsedCount ?? 0);

        var cpuMoeEstimated = false;
        var gpuSetting = ReadInt(settings, "gpu_layers", -1);
        if (gpuLayersAreFactory && gpuSetting > 0 && selected.BlockCount is > 0 && hardware.TotalVramMb > 0)
        {
            var modelWeightMb = Math.Max(selected.SizeMb, selected.ParamsB * 820);
            var hybridMoe = selected.Moe && selected.MoeGpuWeightRatio > 0 && modelWeightMb > hardware.TotalVramMb * 0.72;
            var gpuResidentWeightMb = hybridMoe
                ? modelWeightMb * Math.Clamp(selected.MoeGpuWeightRatio, 0.05, 0.6)
                : modelWeightMb;
            var estimated = GpuLayerEstimator.Estimate(hardware.TotalVramMb, gpuResidentWeightMb, selected.BlockCount.Value, gpuSetting, ReadInt(settings, "context_size", profile.ContextSize));
            settings["gpu_layers"] = JsonValue.Create(estimated);
            cpuMoeEstimated = hybridMoe && estimated > 0;
            WriteProfileValue(settings, "gpu_layers", estimated);
            WriteProfileValue(settings, "gpu_layers_estimated", true);
            WriteProfileValue(settings, "gpu_layers_estimate_note", "conservative metadata estimate; requires target-GPU validation");
        }

        WriteProfileValue(settings, "cpu_moe_enabled", cpuMoeEstimated);

        return selected;
    }

    private static LocalModelInfo? FindModel(IReadOnlyList<LocalModelInfo> models, string configuredPath)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(configuredPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return models.FirstOrDefault(model => string.Equals(NormalizePath(model.Path), fullPath, comparison));
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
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

    private static void WriteProfileValue(JsonObject settings, string key, object value)
    {
        if (settings["hardware_profile"] is not JsonObject profile)
        {
            profile = [];
            settings["hardware_profile"] = profile;
        }

        profile[key] = value switch
        {
            string text => JsonValue.Create(text),
            bool boolean => JsonValue.Create(boolean),
            int integer => JsonValue.Create(integer),
            long integer => JsonValue.Create(integer),
            double number => JsonValue.Create(number),
            _ => JsonValue.Create(value.ToString()),
        };
    }
}
