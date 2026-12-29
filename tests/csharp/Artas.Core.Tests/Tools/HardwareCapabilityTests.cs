using System.Text.Json.Nodes;
using Artas.Core.Hardware;
using Artas.Execution.Hardware;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class HardwareCapabilityTests
{
    [Fact]
    public async Task LinuxHardwareCaptureReturnsEvidenceWithoutAssumingGpu()
    {
        var snapshot = await HardwareCapabilityDetector.CaptureAsync(CancellationToken.None);

        Assert.True(snapshot.CpuCoresLogical > 0);
        Assert.True(snapshot.RamTotalMb > 0);
        Assert.True(snapshot.DiskFreeMb > 0);
        if (snapshot.Gpus.Count == 0)
        {
            Assert.Contains(snapshot.DetectionNotes, note => note.Contains("No GPU acceleration evidence", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void BalancedCpuProfileUsesMeasuredGenerationThreadBudget()
    {
        var snapshot = Snapshot(ramTotalMb: 32768, ramAvailableMb: 24000, logical: 16, physical: 8, cpuPercent: 10);

        var profile = HardwareProfileAdvisor.Recommend(snapshot);

        Assert.Equal("balanced-cpu", profile.Tier);
        Assert.Equal(4096, profile.ContextSize);
        Assert.Equal(0, profile.GpuLayers);
        Assert.Equal(6, profile.InferenceThreads);
        Assert.False(profile.PreferCloudWhenPermitted);
    }

    [Fact]
    public void BalancedCpuProfileKeepsHalfOfSmallerQuadCoreBudget()
    {
        var snapshot = Snapshot(ramTotalMb: 32768, ramAvailableMb: 24000, logical: 8, physical: 4, cpuPercent: 10);

        var profile = HardwareProfileAdvisor.Recommend(snapshot);

        Assert.Equal("balanced-cpu", profile.Tier);
        Assert.Equal(2, profile.InferenceThreads);
    }

    [Fact]
    public void MemoryPressureForcesLiteSingleThreadProfile()
    {
        var snapshot = Snapshot(ramTotalMb: 16384, ramAvailableMb: 1000, logical: 16, physical: 8, cpuPercent: 10);

        var profile = HardwareProfileAdvisor.Recommend(snapshot);

        Assert.Equal("lite", profile.Tier);
        Assert.Equal(2048, profile.ContextSize);
        Assert.Equal(1, profile.InferenceThreads);
        Assert.True(profile.PreferCloudWhenPermitted);
    }

    [Fact]
    public void GpuPressureDoesNotClaimAccelerationHeadroom()
    {
        var gpu = new GpuInfo("Test GPU", "nvidia", 8192, 7900, 90, "cuda/vulkan");
        var snapshot = Snapshot(ramTotalMb: 32768, ramAvailableMb: 24000, logical: 16, physical: 8, cpuPercent: 10, gpus: [gpu]);

        var profile = HardwareProfileAdvisor.Recommend(snapshot);

        Assert.NotEqual("performance", profile.Tier);
        Assert.Equal(1, profile.InferenceThreads);
    }

    [Fact]
    public void AdaptiveDefaultsRespectManualNonFactoryValues()
    {
        var settings = new JsonObject
        {
            ["context_size"] = 12345,
            ["gpu_layers"] = 7,
            ["inference_threads"] = 3,
        };
        var profile = new AdaptiveHardwareProfile("lite", 2048, 0, 1, true, "test");

        HardwareSettingsAdapter.ApplyAdaptiveDefaults(settings, profile);

        Assert.Equal(12345, settings["context_size"]!.GetValue<int>());
        Assert.Equal(7, settings["gpu_layers"]!.GetValue<int>());
        Assert.Equal(3, settings["inference_threads"]!.GetValue<int>());
        Assert.Equal("lite", settings["hardware_profile"]!["tier"]!.GetValue<string>());
    }

    [Fact]
    public void AdaptiveDefaultsReplaceFactoryValues()
    {
        var settings = new JsonObject
        {
            ["context_size"] = 8192,
            ["gpu_layers"] = 99,
            ["inference_threads"] = 0,
        };
        var profile = new AdaptiveHardwareProfile("balanced-cpu", 4096, 0, 4, false, "test");

        HardwareSettingsAdapter.ApplyAdaptiveDefaults(settings, profile);

        Assert.Equal(4096, settings["context_size"]!.GetValue<int>());
        Assert.Equal(0, settings["gpu_layers"]!.GetValue<int>());
        Assert.Equal(4, settings["inference_threads"]!.GetValue<int>());
        Assert.Equal(300, settings["server_sleep_idle"]!.GetValue<int>());

        var liteSettings = new JsonObject { ["server_sleep_idle"] = 20 };
        HardwareSettingsAdapter.ApplyAdaptiveDefaults(liteSettings, new AdaptiveHardwareProfile("lite", 2048, 0, 1, true, "test"));
        Assert.Equal(20, liteSettings["server_sleep_idle"]!.GetValue<int>());
    }

    [Fact]
    public void AdaptiveDefaultsAdaptOnlyAutomaticSpeechModel()
    {
        var automatic = new JsonObject { ["stt_model"] = "auto" };
        var manual = new JsonObject { ["stt_model"] = "small" };
        var profile = new AdaptiveHardwareProfile("lite", 2048, 0, 1, true, "test");

        HardwareSettingsAdapter.ApplyAdaptiveDefaults(automatic, profile);
        HardwareSettingsAdapter.ApplyAdaptiveDefaults(manual, profile);

        Assert.Equal("tiny", automatic["stt_model"]!.GetValue<string>());
        Assert.Equal("small", manual["stt_model"]!.GetValue<string>());

        foreach (var tier in new[] { "balanced-cpu", "balanced-gpu", "performance" })
        {
            var settings = new JsonObject { ["stt_model"] = "auto" };
            HardwareSettingsAdapter.ApplyAdaptiveDefaults(settings, new AdaptiveHardwareProfile(tier, 4096, 0, 4, false, "test"));
            Assert.Equal("base", settings["stt_model"]!.GetValue<string>());
        }
    }

    [Fact]
    public void WindowsGpuParserPrefersRegistryDedicatedMemoryOverCappedAdapterRam()
    {
        const string json = """{"Name":"NVIDIA GeForce RTX 2060 SUPER","AdapterRAM":4294967296,"DedicatedVideoMemory":8589934592}""";

        var gpu = Assert.Single(HardwareCapabilityDetector.ParseWindowsGpuJson(json));

        Assert.Equal("nvidia", gpu.Vendor);
        Assert.Equal(8192, gpu.VramTotalMb);
        Assert.Equal("windows-registry-dedicated", gpu.Backend);
    }

    [Fact]
    public void WindowsGpuParserFallsBackToAdapterRamWhenRegistryMemoryMissing()
    {
        const string json = """[{"Name":"NVIDIA GeForce RTX 2060 SUPER","AdapterRAM":2147483648,"DedicatedVideoMemory":null}]""";

        var gpu = Assert.Single(HardwareCapabilityDetector.ParseWindowsGpuJson(json));

        Assert.Equal(2048, gpu.VramTotalMb);
        Assert.Equal("windows-cim", gpu.Backend);
    }

    private static HardwareSnapshot Snapshot(long ramTotalMb, long ramAvailableMb, int logical, int physical, double cpuPercent, IReadOnlyList<GpuInfo>? gpus = null) =>
        new("Linux", "x64", "CPU", physical, logical, ramTotalMb, ramAvailableMb, 100.0 * (1.0 - ramAvailableMb / (double)ramTotalMb), cpuPercent, 10000, gpus ?? [], [], DateTimeOffset.UtcNow);
}
