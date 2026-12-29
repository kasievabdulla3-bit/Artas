namespace Artas.Core.Hardware;

public sealed record AdaptiveHardwareProfile(string Tier, int ContextSize, int GpuLayers, int InferenceThreads, bool PreferCloudWhenPermitted, string Reason);

public static class HardwareProfileAdvisor
{
    public static AdaptiveHardwareProfile Recommend(HardwareSnapshot hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        var vram = hardware.TotalVramMb;
        string tier;
        int context;
        int gpuLayers;
        int threads;
        if (hardware.RamTotalMb < 6144 || hardware.MemoryPressure)
        {
            tier = "lite";
            context = 2048;
            gpuLayers = 0;
            threads = 1;
        }
        else if (vram >= 8192 && !hardware.GpuPressure)
        {
            tier = "performance";
            context = 8192;
            gpuLayers = 99;
            threads = AdaptiveInferenceThreads(hardware, 6);
        }
        else if (vram >= 4096 && !hardware.GpuPressure)
        {
            tier = "balanced-gpu";
            context = 6144;
            gpuLayers = 40;
            threads = AdaptiveInferenceThreads(hardware, 2);
        }
        else if (hardware.RamTotalMb >= 12288 && !hardware.MemoryPressure)
        {
            tier = "balanced-cpu";
            context = 4096;
            gpuLayers = 0;
            threads = AdaptiveInferenceThreads(hardware, 6);
        }
        else
        {
            tier = "lite";
            context = 2048;
            gpuLayers = 0;
            threads = 1;
        }

        if (hardware.GpuPressure || hardware.MemoryPressure || hardware.CpuPressure)
        {
            threads = 1;
        }

        return new AdaptiveHardwareProfile(
            tier,
            context,
            gpuLayers,
            threads,
            tier == "lite" || hardware.MemoryPressure || hardware.CpuPressure,
            ProfileReason(hardware, tier));
    }

    private static int AdaptiveInferenceThreads(HardwareSnapshot hardware, int cap)
    {
        var cores = hardware.CpuCoresPhysical ?? hardware.CpuCoresLogical;
        if (cores <= 2 || hardware.MemoryPressure || hardware.GpuPressure || hardware.CpuPressure)
        {
            return 1;
        }

        var threadBudget = cores >= 8 ? cores - 2 : cores / 2;
        return Math.Max(1, Math.Min(cap, threadBudget));
    }

    private static string ProfileReason(HardwareSnapshot hardware, string tier)
    {
        if (hardware.MemoryPressure)
        {
            return "обнаружено высокое потребление ОЗУ — локальная нагрузка ограничена";
        }

        if (hardware.CpuPressure)
        {
            return "CPU сильно занят — локальный инференс ограничен и нетривиальные задачи могут уйти в разрешённое облако";
        }

        if (hardware.GpuPressure)
        {
            return "GPU/VRAM заняты — локальный инференс ограничен";
        }

        if (tier == "performance")
        {
            return "достаточно VRAM для ускоренной локальной модели";
        }

        if (tier.StartsWith("balanced", StringComparison.Ordinal))
        {
            return "ресурсов достаточно для сбалансированного локального режима";
        }

        return "слабые или занятые ресурсы — приоритет детерминированным и облачным маршрутам";
    }
}
