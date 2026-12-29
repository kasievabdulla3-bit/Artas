using System.Text;
using System.Text.Json.Nodes;
using Artas.Core.Hardware;
using Artas.Core.Models;
using Artas.Execution.Models;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class GgufModelInventoryTests
{
    [Fact]
    public void GgufReaderExtractsBoundedHardwareMetadataAndSkipsArrays()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "test-0.8b-Q4_K_M.gguf");
            WriteValidGguf(path);

            var metadata = GgufMetadataReader.Read(path);

            Assert.NotNull(metadata);
            Assert.Equal("llama", metadata.Architecture);
            Assert.Equal("Test Model", metadata.ModelName);
            Assert.Equal(800_000_000, metadata.ParameterCount);
            Assert.Equal(0.8, metadata.ParamsB);
            Assert.Equal("Q4_K_M", metadata.Quant);
            Assert.Equal(4096, metadata.ContextLength);
            Assert.Equal(32, metadata.BlockCount);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void GgufReaderKeepsMetadataCollectedBeforeLargeTokenizerArray()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "large-tokenizer.gguf");
            using (var stream = File.Create(path))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false))
            {
                writer.Write(Encoding.ASCII.GetBytes("GGUF"));
                writer.Write(3u);
                writer.Write(0UL);
                writer.Write(6UL);
                WriteStringValue(writer, "general.architecture", "llama");
                WriteStringValue(writer, "general.name", "Test Model");
                WriteUInt32Value(writer, "llama.context_length", 4096u);
                WriteUInt32Value(writer, "llama.block_count", 32u);
                WriteKey(writer, "tokenizer.ggml.tokens", 9);
                writer.Write(8u);
                writer.Write(1UL);
                writer.Write(3UL * 1024 * 1024);
                writer.Write(new byte[3 * 1024 * 1024]);
                WriteStringValue(writer, "general.file_type", "not-a-number");
            }

            var metadata = GgufMetadataReader.Read(path);

            Assert.NotNull(metadata);
            Assert.Equal("llama", metadata.Architecture);
            Assert.Equal(4096, metadata.ContextLength);
            Assert.Equal(32, metadata.BlockCount);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void GgufReaderFailsClosedForMalformedInput()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "bad.gguf");
            File.WriteAllBytes(path, [71, 71, 85, 70, 3, 0]);

            Assert.Null(GgufMetadataReader.Read(path));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InventoryUsesHeaderMetadataOverFilenameAndIgnoresNonGgufFiles()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "misleading-99B-Q8_0.gguf");
            WriteValidGguf(path);
            File.WriteAllText(Path.Combine(directory, "notes.txt"), "not a model");

            var models = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            var model = Assert.Single(models);
            Assert.Equal(0.8, model.ParamsB);
            Assert.Equal("Q4_K_M", model.Quant);
            Assert.Equal(4096, model.ContextLength);
            Assert.Equal(32, model.BlockCount);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InventoryAggregatesPrimaryMultipartWeightAndMarksMissingSiblings()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = Path.Combine(directory, "manual-moe-00001-of-00003.gguf");
            var second = Path.Combine(directory, "manual-moe-00002-of-00003.gguf");
            var third = Path.Combine(directory, "manual-moe-00003-of-00003.gguf");
            WriteValidGguf(primary);
            await File.WriteAllBytesAsync(second, new byte[1024 * 1024 + 128]);
            await File.WriteAllBytesAsync(third, new byte[1536 * 1024 + 256]);

            var complete = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            var model = Assert.Single(complete);
            Assert.Equal(primary, model.Path);
            Assert.True(model.MultiPart);
            Assert.False(model.Incomplete);
            Assert.Equal(0, model.MissingParts);
            Assert.True(model.SizeMb >= 2);

            File.Delete(second);
            var incomplete = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            model = Assert.Single(incomplete);
            Assert.True(model.MultiPart);
            Assert.True(model.Incomplete);
            Assert.Equal(1, model.MissingParts);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InventorySkipsAuxiliaryMultipartShardsAsStandaloneModels()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = Path.Combine(directory, "manual-moe-00001-of-00002.gguf");
            var auxiliary = Path.Combine(directory, "manual-moe-00002-of-00002.gguf");
            WriteValidGguf(primary);
            await File.WriteAllBytesAsync(auxiliary, new byte[1024]);

            var models = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            var model = Assert.Single(models);
            Assert.Equal(primary, model.Path);
            Assert.True(model.MultiPart);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InventoryReadsArchitectureScopedExpertMetadataWithoutInferringActiveParameters()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "manual-qwen4-moe.gguf");
            WriteMoeGguf(path, 256, 8);

            var models = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            var model = Assert.Single(models);
            Assert.Equal("qwen4exp", model.Architecture);
            Assert.Equal(256, model.ExpertCount);
            Assert.Equal(8, model.ExpertUsedCount);
            Assert.True(model.Moe);
            Assert.Equal(0, model.ActiveParamsB);
            Assert.Equal(0, model.MoeGpuWeightRatio);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InventoryDoesNotTrustInconsistentExpertUsageAsMoeEvidence()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "manual-inconsistent-moe.gguf");
            WriteMoeGguf(path, 256, 300);

            var models = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            var model = Assert.Single(models);
            Assert.Equal(256, model.ExpertCount);
            Assert.Equal(300, model.ExpertUsedCount);
            Assert.False(model.Moe);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InventoryIgnoresExpertMetadataFromForeignArchitectureNamespace()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "manual-foreign-moe.gguf");
            WriteMoeGguf(path, 256, 8, architecture: "llama", keyArchitecture: "qwen4exp");

            var models = await GgufModelInventory.DiscoverAsync([directory], CancellationToken.None);

            var model = Assert.Single(models);
            Assert.Equal("llama", model.Architecture);
            Assert.Null(model.ExpertCount);
            Assert.Null(model.ExpertUsedCount);
            Assert.False(model.Moe);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SelectorNeverChoosesIncompleteMultipartModel()
    {
        var complete = Model("complete.gguf", 600, .8);
        var incomplete = new LocalModelInfo("/models/incomplete.gguf", "incomplete.gguf", 100, 35, "Q2_K", "moe", "Incomplete", 35_000_000_000, 4096, 48, 10, MultiPart: true, Incomplete: true, MissingParts: 2, Moe: true);
        var hardware = Hardware(ramTotal: 32768, ramAvailable: 24000);

        var fit = LocalModelSelector.Choose([incomplete, complete], hardware);

        Assert.NotNull(fit);
        Assert.Equal(complete, fit.Model);
        Assert.Null(LocalModelSelector.Choose([incomplete], hardware));
    }

    [Fact]
    public void SelectorUsesCombinedHostAndVramBudgetOnlyForMoe()
    {
        var moe = new LocalModelInfo("/models/moe.gguf", "moe.gguf", 26000, 35, "Q2_K", "moe", "MoE", 35_000_000_000, 4096, 48, 10, MultiPart: true, Moe: true, ActiveParamsB: 3, MoeGpuWeightRatio: .22);
        var hardware = new HardwareSnapshot(
            "Linux",
            "x64",
            "CPU",
            8,
            16,
            32768,
            30000,
            10,
            10,
            1000,
            [new GpuInfo("GPU", "nvidia", 8192, 1000, 10, "nvidia-driver")],
            [],
            DateTimeOffset.UtcNow);

        var fit = LocalModelSelector.Choose([moe], hardware);

        Assert.NotNull(fit);
        Assert.True(fit.FitConfident);
        var starvedHost = hardware with { RamAvailableMb = 3000 };
        var starvedFit = LocalModelSelector.Choose([moe], starvedHost);
        Assert.NotNull(starvedFit);
        Assert.False(starvedFit.FitConfident);
    }

    [Fact]
    public void SelectorChoosesLargestModelInsideConservativeMemoryBudget()
    {
        var small = Model("small.gguf", 600, .8);
        var large = Model("large.gguf", 5000, 7);
        var hardware = Hardware(ramTotal: 32768, ramAvailable: 24000);

        var fit = LocalModelSelector.Choose([small, large], hardware);

        Assert.NotNull(fit);
        Assert.Equal(large, fit.Model);
        Assert.True(fit.FitConfident);
        Assert.True(fit.BudgetMb > 5000);
    }

    [Fact]
    public void SelectorFallsBackToLeastDemandingModelWhenNothingFits()
    {
        var small = Model("small.gguf", 600, .8);
        var large = Model("large.gguf", 5000, 7);
        var hardware = Hardware(ramTotal: 4096, ramAvailable: 2600);

        var fit = LocalModelSelector.Choose([large, small], hardware);

        Assert.NotNull(fit);
        Assert.Equal(small, fit.Model);
        Assert.False(fit.FitConfident);
    }

    [Fact]
    public void ModelAdapterCapsContextAndEstimatesGpuLayersOnlyFromMetadata()
    {
        var model = new LocalModelInfo("/models/model.gguf", "model.gguf", 5000, 7, "Q4_K_M", "llama", "Model", 7_000_000_000, 4096, 32, 15);
        var gpu = new GpuInfo("GPU", "nvidia", 8192, 1000, 10, "nvidia-driver");
        var hardware = new HardwareSnapshot("Linux", "x64", "CPU", 8, 16, 32768, 24000, 25, 10, 1000, [gpu], [], DateTimeOffset.UtcNow);
        var profile = HardwareProfileAdvisor.Recommend(hardware);
        var settings = new JsonObject
        {
            ["model_path"] = string.Empty,
            ["model_selection_mode"] = "auto",
            ["llama_bin_dir"] = string.Empty,
            ["context_size"] = profile.ContextSize,
            ["gpu_layers"] = profile.GpuLayers,
        };

        var selected = ModelSettingsAdapter.Apply(settings, hardware, profile, [model]);

        Assert.Equal(model, selected);
        Assert.Equal(string.Empty, settings["model_path"]!.GetValue<string>());
        Assert.Equal(model.Path, settings["hardware_profile"]!["selected_model_path"]!.GetValue<string>());
        Assert.Equal(4096, settings["context_size"]!.GetValue<int>());
        var layers = settings["gpu_layers"]!.GetValue<int>();
        Assert.InRange(layers, 1, 32);
        Assert.True(settings["hardware_profile"]!["gpu_layers_estimated"]!.GetValue<bool>());
        Assert.Contains("requires target-GPU validation", settings["hardware_profile"]!["gpu_layers_estimate_note"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void ModelAdapterUsesReducedGpuResidentWeightForHybridMoeEstimate()
    {
        var model = new LocalModelInfo("/models/moe.gguf", "moe.gguf", 26000, 35, "Q2_K", "moe", "MoE", 35_000_000_000, 4096, 48, 10, MultiPart: true, Moe: true, ActiveParamsB: 3, MoeGpuWeightRatio: .22, ExpertCount: 256, ExpertUsedCount: 8);
        var gpu = new GpuInfo("GPU", "nvidia", 8192, 1000, 10, "nvidia-driver");
        var hardware = new HardwareSnapshot("Linux", "x64", "CPU", 8, 16, 32768, 30000, 10, 10, 1000, [gpu], [], DateTimeOffset.UtcNow);
        var profile = HardwareProfileAdvisor.Recommend(hardware);
        var settings = new JsonObject
        {
            ["model_path"] = string.Empty,
            ["model_selection_mode"] = "auto",
            ["llama_bin_dir"] = string.Empty,
            ["context_size"] = profile.ContextSize,
            ["gpu_layers"] = profile.GpuLayers,
        };

        var selected = ModelSettingsAdapter.Apply(settings, hardware, profile, [model]);

        Assert.Equal(model, selected);
        Assert.True(settings["hardware_profile"]!["selected_model_moe"]!.GetValue<bool>());
        Assert.True(settings["hardware_profile"]!["cpu_moe_enabled"]!.GetValue<bool>());
        Assert.InRange(settings["gpu_layers"]!.GetValue<int>(), 1, 48);
        Assert.Equal(3.0, settings["hardware_profile"]!["selected_model_active_params_b"]!.GetValue<double>());
        Assert.Equal(256, settings["hardware_profile"]!["selected_model_expert_count"]!.GetValue<int>());
        Assert.Equal(8, settings["hardware_profile"]!["selected_model_expert_used_count"]!.GetValue<int>());
    }

    [Fact]
    public void ModelAdapterDoesNotReduceGpuWeightEstimateWhenMoeRatioIsUnknown()
    {
        LocalModelInfo UnknownMoe() => new("/models/manual-moe.gguf", "manual-moe.gguf", 26000, 35, "Q2_K", "qwen4exp", "Manual MoE", null, 4096, 40, 10, Moe: true, ExpertCount: 256, ExpertUsedCount: 8);
        LocalModelInfo DenseSameWeights() => new("/models/dense.gguf", "dense.gguf", 26000, 35, "Q2_K", "dense", "Dense", 35_000_000_000, 4096, 40, 10);
        var gpu = new GpuInfo("GPU", "nvidia", 8192, 1000, 10, "nvidia-driver");
        var hardware = new HardwareSnapshot("Linux", "x64", "CPU", 8, 16, 32768, 30000, 10, 10, 1000, [gpu], [], DateTimeOffset.UtcNow);
        var profile = HardwareProfileAdvisor.Recommend(hardware);
        JsonObject Settings() => new()
        {
            ["model_path"] = string.Empty,
            ["model_selection_mode"] = "auto",
            ["llama_bin_dir"] = string.Empty,
            ["context_size"] = profile.ContextSize,
            ["gpu_layers"] = profile.GpuLayers,
        };
        var moeSettings = Settings();
        var denseSettings = Settings();

        ModelSettingsAdapter.Apply(moeSettings, hardware, profile, [UnknownMoe()]);
        ModelSettingsAdapter.Apply(denseSettings, hardware, profile, [DenseSameWeights()]);

        Assert.False(moeSettings["hardware_profile"]!["cpu_moe_enabled"]!.GetValue<bool>());
        Assert.Equal(denseSettings["gpu_layers"]!.GetValue<int>(), moeSettings["gpu_layers"]!.GetValue<int>());
    }

    [Fact]
    public void ModelAdapterDoesNotLeaveStaleMoeMetadataWhenDenseModelIsSelected()
    {
        var dense = Model("/models/dense.gguf", 700, .8);
        var hardware = Hardware(ramTotal: 8192, ramAvailable: 6000);
        var profile = HardwareProfileAdvisor.Recommend(hardware);
        var settings = new JsonObject
        {
            ["model_path"] = string.Empty,
            ["model_selection_mode"] = "auto",
            ["llama_bin_dir"] = string.Empty,
            ["context_size"] = profile.ContextSize,
            ["gpu_layers"] = profile.GpuLayers,
            ["hardware_profile"] = new JsonObject
            {
                ["selected_model_moe"] = true,
                ["selected_model_active_params_b"] = 3.0,
                ["selected_model_moe_gpu_weight_ratio"] = .22,
                ["selected_model_expert_count"] = 256,
                ["selected_model_expert_used_count"] = 8,
                ["cpu_moe_enabled"] = true,
            },
        };

        var selected = ModelSettingsAdapter.Apply(settings, hardware, profile, [dense]);

        Assert.Equal(dense, selected);
        Assert.False(settings["hardware_profile"]!["selected_model_moe"]!.GetValue<bool>());
        Assert.Equal(0.0, settings["hardware_profile"]!["selected_model_active_params_b"]!.GetValue<double>());
        Assert.Equal(0.0, settings["hardware_profile"]!["selected_model_moe_gpu_weight_ratio"]!.GetValue<double>());
        Assert.Equal(0, settings["hardware_profile"]!["selected_model_expert_count"]!.GetValue<int>());
        Assert.Equal(0, settings["hardware_profile"]!["selected_model_expert_used_count"]!.GetValue<int>());
        Assert.False(settings["hardware_profile"]!["cpu_moe_enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void ModelAdapterDoesNotSubstituteAnotherModelForManualPath()
    {
        var configured = Model("/models/manual.gguf", 600, .8);
        var other = Model("/models/other.gguf", 5000, 7);
        var hardware = Hardware(ramTotal: 32768, ramAvailable: 24000);
        var profile = HardwareProfileAdvisor.Recommend(hardware);
        var settings = new JsonObject
        {
            ["model_path"] = configured.Path,
            ["model_selection_mode"] = "auto",
            ["llama_bin_dir"] = string.Empty,
            ["context_size"] = profile.ContextSize,
            ["gpu_layers"] = profile.GpuLayers,
        };

        var selected = ModelSettingsAdapter.Apply(settings, hardware, profile, [configured, other]);

        Assert.Equal(configured, selected);
        Assert.Equal(configured.Path, settings["model_path"]!.GetValue<string>());
    }

    [Fact]
    public void ModelAdapterPreservesManualContextAndGpuLayerValues()
    {
        var model = new LocalModelInfo("/models/model.gguf", "model.gguf", 5000, 7, "Q4_K_M", "llama", "Model", 7_000_000_000, 4096, 32, 15);
        var gpu = new GpuInfo("GPU", "nvidia", 8192, 1000, 10, "nvidia-driver");
        var hardware = new HardwareSnapshot("Linux", "x64", "CPU", 8, 16, 32768, 24000, 25, 10, 1000, [gpu], [], DateTimeOffset.UtcNow);
        var profile = HardwareProfileAdvisor.Recommend(hardware);
        var settings = new JsonObject
        {
            ["model_path"] = string.Empty,
            ["model_selection_mode"] = "auto",
            ["llama_bin_dir"] = string.Empty,
            ["context_size"] = 8192,
            ["gpu_layers"] = 17,
        };

        ModelSettingsAdapter.Apply(settings, hardware, profile, [model], contextSizeIsFactory: false, gpuLayersAreFactory: false);

        Assert.Equal(8192, settings["context_size"]!.GetValue<int>());
        Assert.Equal(17, settings["gpu_layers"]!.GetValue<int>());
        Assert.False(settings["hardware_profile"]!["gpu_layers_estimated"]?.GetValue<bool>() == true);
    }

    private static LocalModelInfo Model(string path, long sizeMb, double paramsB) =>
        new(path, Path.GetFileName(path), sizeMb, paramsB, "Q4_K_M", "llama", Path.GetFileName(path), (long)(paramsB * 1_000_000_000), 4096, 32, 15);

    private static HardwareSnapshot Hardware(long ramTotal, long ramAvailable) =>
        new("Linux", "x64", "CPU", 8, 16, ramTotal, ramAvailable, 100.0 * (1.0 - ramAvailable / (double)ramTotal), 10, 1000, [], [], DateTimeOffset.UtcNow);

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-gguf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteMoeGguf(string path, uint expertCount, uint expertUsedCount, string architecture = "qwen4exp", string? keyArchitecture = null)
    {
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("GGUF"));
        writer.Write(3u);
        writer.Write(0UL);
        writer.Write(8UL);
        WriteStringValue(writer, "general.architecture", architecture);
        keyArchitecture ??= architecture;
        WriteStringValue(writer, "general.name", "Test MoE");
        WriteUInt32Value(writer, "general.file_type", 10u);
        WriteStringArray(writer, "tokenizer.ggml.tokens", ["one", "two"]);
        WriteUInt32Value(writer, keyArchitecture + ".expert_count", expertCount);
        WriteUInt32Value(writer, keyArchitecture + ".expert_used_count", expertUsedCount);
        WriteUInt32Value(writer, keyArchitecture + ".context_length", 1_048_576u);
        WriteUInt32Value(writer, keyArchitecture + ".block_count", 40u);
    }

    private static void WriteValidGguf(string path)
    {
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("GGUF"));
        writer.Write(3u);
        writer.Write(0UL);
        writer.Write(7UL);
        WriteStringValue(writer, "general.architecture", "llama");
        WriteStringValue(writer, "general.name", "Test Model");
        WriteUInt64Value(writer, "general.parameter_count", 800_000_000UL);
        WriteUInt32Value(writer, "general.file_type", 15u);
        WriteStringArray(writer, "tokenizer.ggml.tokens", ["one", "two"]);
        WriteUInt32Value(writer, "llama.context_length", 4096u);
        WriteUInt32Value(writer, "llama.block_count", 32u);
    }

    private static void WriteKey(BinaryWriter writer, string key, uint type)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
        writer.Write(type);
    }

    private static void WriteStringValue(BinaryWriter writer, string key, string value)
    {
        WriteKey(writer, key, 8);
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteUInt32Value(BinaryWriter writer, string key, uint value)
    {
        WriteKey(writer, key, 4);
        writer.Write(value);
    }

    private static void WriteUInt64Value(BinaryWriter writer, string key, ulong value)
    {
        WriteKey(writer, key, 10);
        writer.Write(value);
    }

    private static void WriteStringArray(BinaryWriter writer, string key, IReadOnlyList<string> values)
    {
        WriteKey(writer, key, 9);
        writer.Write(8u);
        writer.Write((ulong)values.Count);
        foreach (var value in values)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            writer.Write((ulong)bytes.Length);
            writer.Write(bytes);
        }
    }
}
