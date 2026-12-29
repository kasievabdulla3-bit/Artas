using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Artas.AI.Contracts;
using Artas.AI.Runtime;
using Artas.Core.Errors;
using Artas.Core.Hardware;
using Artas.Core.Models;
using Artas.Execution.Models;
using Artas.Execution.Reasoning;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class PinnedModelDownloadTests
{
    [Fact]
    public async Task ModelDownloadPublishesOnlyHashAndGgufValidatedArtifact()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var handler = new StaticModelHandler(bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.True(service.TryGetReadyModel(out var path));
            Assert.True(File.Exists(path));
            Assert.Equal(bytes.Length, new FileInfo(path).Length);
            Assert.False(File.Exists(path + ".part"));
            Assert.Equal(ModelDownloadStatus.Done, service.Snapshot.Status);
            Assert.True(File.Exists(Path.Combine(directory, "model_registry.json")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task MultipartCatalogDownloadPublishesOnlyCompleteValidatedShardSet()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = CreateModelBytes(4096);
            var second = CreatePlainBytes(1536, 21);
            var third = CreatePlainBytes(1024, 77);
            var artifact = MultipartArtifact(primary, second, third);
            var handler = new MultiModelHandler(MultipartResponses(artifact, primary, second, third));
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.True(service.TryGetReadyModel(out var path));
            Assert.Equal(Path.Combine(directory, "models", artifact.FileName), path);
            foreach (var part in artifact.FileParts)
            {
                var finalPath = Path.Combine(directory, "models", part.FileName);
                Assert.True(File.Exists(finalPath));
                Assert.False(File.Exists(finalPath + ".part"));
            }

            var registry = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "model_registry.json")))!.AsObject();
            var entry = registry["entries"]!.AsObject()[artifact.Id]!.AsObject();
            Assert.Equal(2, entry["parts"]!.AsArray().Count);
            Assert.Equal(artifact.SizeBytes, service.Snapshot.TotalBytes);
            Assert.Equal(artifact.SizeBytes, service.Snapshot.DownloadedBytes);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task MultipartCatalogDownloadResumesSiblingShardWithValidatedRange()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = CreateModelBytes(4096);
            var second = CreatePlainBytes(2048, 21);
            var third = CreatePlainBytes(1024, 77);
            var artifact = MultipartArtifact(primary, second, third);
            var handler = new MultiModelHandler(MultipartResponses(artifact, primary, second, third));
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var partialSecond = Path.Combine(models, artifact.FileParts[1].FileName) + ".part";
            await File.WriteAllBytesAsync(partialSecond, second[..1200]);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.Equal(1200, handler.RangeStartFor(artifact.FileParts[1].Url));
            Assert.Equal(second, await File.ReadAllBytesAsync(Path.Combine(models, artifact.FileParts[1].FileName)));
            Assert.True(service.TryGetReadyModel(out _));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ExistingInvalidMultipartSiblingIsNeverOverwritten()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = CreateModelBytes(4096);
            var second = CreatePlainBytes(1536, 21);
            var third = CreatePlainBytes(1024, 77);
            var artifact = MultipartArtifact(primary, second, third);
            var foreign = CreatePlainBytes(second.Length, 99);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var siblingPath = Path.Combine(models, artifact.FileParts[1].FileName);
            await File.WriteAllBytesAsync(siblingPath, foreign);
            var handler = new MultiModelHandler(MultipartResponses(artifact, primary, second, third));
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForStatusAsync(service, ModelDownloadStatus.Error);

            Assert.False(service.TryGetReadyModel(out _));
            Assert.Equal(foreign, await File.ReadAllBytesAsync(siblingPath));
            Assert.Equal(0, handler.Calls);
            Assert.Contains("не перезаписывает", service.Snapshot.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AuxiliaryMultipartShardCannotBeSelectedAsPrimaryModel()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = CreateModelBytes(4096);
            var second = CreatePlainBytes(1536, 21);
            var third = CreatePlainBytes(1024, 77);
            var artifact = MultipartArtifact(primary, second, third);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var auxiliaryPath = Path.Combine(models, artifact.FileParts[1].FileName);
            await File.WriteAllBytesAsync(auxiliaryPath, second);
            using var service = new PinnedModelDownloadService(new HttpClient(new MultiModelHandler(new Dictionary<string, byte[]>())), directory, artifact);

            var validation = await service.ValidateCatalogCandidateReadOnlyAsync(auxiliaryPath, CancellationToken.None);

            Assert.False(validation.Trusted);
            Assert.Contains("auxiliary", validation.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task MissingMultipartSiblingBlocksCatalogValidationEvenWhenPrimaryIsValid()
    {
        var directory = CreateTempDirectory();
        try
        {
            var primary = CreateModelBytes(4096);
            var second = CreatePlainBytes(1536, 21);
            var third = CreatePlainBytes(1024, 77);
            var artifact = MultipartArtifact(primary, second, third);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var primaryPath = Path.Combine(models, artifact.FileName);
            await File.WriteAllBytesAsync(primaryPath, primary);
            await File.WriteAllBytesAsync(Path.Combine(models, artifact.FileParts[1].FileName), second);
            using var service = new PinnedModelDownloadService(new HttpClient(new MultiModelHandler(new Dictionary<string, byte[]>())), directory, artifact);

            var validation = await service.ValidateCatalogCandidateReadOnlyAsync(primaryPath, CancellationToken.None);

            Assert.False(validation.Trusted);
            Assert.Contains("sibling shard", validation.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void PinnedMultipartCatalogEntriesHaveExactShardSetsAndInstallationGates()
    {
        foreach (var artifact in PinnedModelCatalog.All)
        {
            artifact.ValidateDefinition();
        }

        Assert.Equal(3, PinnedModelCatalog.Qwen35BQ2.FileParts.Count);
        Assert.Equal(3, PinnedModelCatalog.Qwen35BQ4.FileParts.Count);
        Assert.Equal(27864673920, PinnedModelCatalog.Qwen35BQ2.SizeBytes);
        Assert.Equal(32897838496, PinnedModelCatalog.Qwen35BQ4.SizeBytes);
        Assert.Equal(PinnedModelCatalog.Qwen35BQ2.SizeBytes, PinnedModelCatalog.Qwen35BQ2.FileParts.Sum(part => part.SizeBytes));
        Assert.Equal(PinnedModelCatalog.Qwen35BQ4.SizeBytes, PinnedModelCatalog.Qwen35BQ4.FileParts.Sum(part => part.SizeBytes));
        Assert.True(PinnedModelCatalog.Qwen35BQ2.IsMoe);
        Assert.Equal(3.0, PinnedModelCatalog.Qwen35BQ2.ActiveParamsB);
        Assert.Throws<ArgumentException>(() => (PinnedModelCatalog.Qwen35BQ2 with { MoeGpuWeightRatio = 0 }).ValidateDefinition());
        Assert.Equal(24576, PinnedModelCatalog.Qwen35BQ2.InstallMinRamMb);
        Assert.Equal(28672, PinnedModelCatalog.Qwen35BQ4.InstallMinRamMb);

        Assert.Equal(8, PinnedModelCatalog.All.Count);
        Assert.Contains(PinnedModelCatalog.All, artifact => artifact.Id == "qwen25-coder-7b");
        Assert.Contains(PinnedModelCatalog.All, artifact => artifact.Id == "glm47-flash-q4km");
        Assert.Equal(4683073536, PinnedModelCatalog.Coder7B.SizeBytes);
        Assert.Equal("509287f78cb4d4cf6b3843734733b914b2c158e43e22a7f4bf5e963800894d3c", PinnedModelCatalog.Coder7B.Sha256);
        Assert.Equal(18312339808, PinnedModelCatalog.Glm47Flash.SizeBytes);
        Assert.Equal("29837ed2c0fc5f51981adf8ac8083fcf80743c598381f13e9f06cbad0498b174", PinnedModelCatalog.Glm47Flash.Sha256);
        Assert.False(PinnedModelCatalog.Coder7B.AutomaticSelection);
        Assert.False(PinnedModelCatalog.Glm47Flash.AutomaticSelection);
    }

    [Fact]
    public async Task ModelDownloadCanUseExplicitDownloadedModelsDirectoryOutsideDataDirectory()
    {
        var directory = CreateTempDirectory();
        var explicitModelsDirectory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            using var service = new PinnedModelDownloadService(
                new HttpClient(new StaticModelHandler(bytes)),
                directory,
                [artifact],
                modelsDirectory: explicitModelsDirectory);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.True(service.TryGetReadyModel(out var path));
            Assert.Equal(Path.Combine(explicitModelsDirectory, artifact.FileName), path);
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(Path.Combine(directory, "models", artifact.FileName)));
            Assert.True(File.Exists(Path.Combine(directory, "model_registry.json")));
        }
        finally
        {
            Directory.Delete(directory, true);
            Directory.Delete(explicitModelsDirectory, true);
        }
    }

    [Fact]
    public async Task ModelDownloadResumesPartialArtifactWithValidatedRange()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(8192);
            var artifact = Artifact(bytes);
            var handler = new StaticModelHandler(bytes);
            Directory.CreateDirectory(Path.Combine(directory, "models"));
            var part = Path.Combine(directory, "models", artifact.FileName + ".part");
            await File.WriteAllBytesAsync(part, bytes[..3000]);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.True(service.TryGetReadyModel(out _));
            Assert.Equal(3000, handler.LastRangeStart);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, "models", artifact.FileName)));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ModelDownloadReconnectsWithValidatedRangeWhenResponseEndsEarly()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(8192);
            var artifact = Artifact(bytes);
            var handler = new FragmentedModelHandler(bytes, 3000);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.True(service.TryGetReadyModel(out _));
            Assert.True(handler.Calls >= 2);
            Assert.Equal(3000, handler.LastRangeStart);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, "models", artifact.FileName)));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LargeModelDownloadUsesOrderedParallelRangesAndReconnectsEarlyEof()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(70 * 1024 * 1024);
            var artifact = Artifact(bytes);
            var handler = new ParallelRangeModelHandler(bytes, truncateFirstResponse: true);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForReadyAsync(service);

            Assert.True(service.TryGetReadyModel(out var path));
            Assert.True(handler.MaxActiveRequests >= 2);
            Assert.True(handler.Requests >= 5);
            Assert.Equal(70L * 1024 * 1024, new FileInfo(path).Length);
            Assert.Contains(handler.Ranges, range => range is { Start: 0, End: 16 * 1024 * 1024 - 1 });
            Assert.Contains(handler.Ranges, range => range is { Start: 16L * 1024 * 1024, End: 32 * 1024 * 1024 - 1 });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InvalidResumeContentRangeDoesNotMixBytesIntoPartialModel()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(8192);
            var artifact = Artifact(bytes);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var partialPath = Path.Combine(models, artifact.FileName) + ".part";
            var originalPartial = bytes[..3000];
            await File.WriteAllBytesAsync(partialPath, originalPartial);
            using var service = new PinnedModelDownloadService(new HttpClient(new InvalidRangeModelHandler(bytes)), directory, artifact);

            service.EnsureStarted();
            await WaitForStatusAsync(service, ModelDownloadStatus.Error);

            Assert.False(service.TryGetReadyModel(out _));
            Assert.Equal(originalPartial, await File.ReadAllBytesAsync(partialPath));
            Assert.Contains("Content-Range", service.Snapshot.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ExistingMismatchedCatalogFileIsNeverOverwritten()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var foreign = Encoding.UTF8.GetBytes("user-owned file").Concat(new byte[4096 - 15]).ToArray();
            Directory.CreateDirectory(Path.Combine(directory, "models"));
            var target = Path.Combine(directory, "models", artifact.FileName);
            await File.WriteAllBytesAsync(target, foreign);
            var handler = new StaticModelHandler(bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);

            service.EnsureStarted();
            await WaitForStatusAsync(service, ModelDownloadStatus.Error);

            Assert.False(service.TryGetReadyModel(out _));
            Assert.Equal(foreign, await File.ReadAllBytesAsync(target));
            Assert.Contains("не перезаписывает", service.Snapshot.Message, StringComparison.Ordinal);
            Assert.Equal(0, handler.Calls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CatalogAdvisorRecommendsDenseFourBForEightCoreCpuAndUsesTwoBFallbackForManualSelection()
    {
        var hardware = new HardwareSnapshot(
            "Linux",
            "x86_64",
            "test cpu",
            8,
            8,
            32768,
            30000,
            20,
            20,
            100000,
            Array.Empty<GpuInfo>(),
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);

        Assert.Equal(4, PinnedModelCatalog.RecommendedModelLevel(hardware));
        Assert.Equal("qwen35-4b-q4km", PinnedModelCatalog.RecommendedArtifact(hardware).Id);
        var automatic = PinnedModelCatalog.StartupArtifacts(hardware, manualModelSelection: false);
        Assert.Equal(["qwen35-2b-q4km", "qwen35-4b-q4km"], automatic.Select(artifact => artifact.Id).ToArray());
        Assert.Equal(["qwen35-2b-q4km"], PinnedModelCatalog.StartupArtifacts(hardware, manualModelSelection: true).Select(artifact => artifact.Id).ToArray());
    }

    [Fact]
    public void CatalogAdvisorRecommendsDenseNineBOnlyWhenCpuOrGpuEvidenceJustifiesLatencyCost()
    {
        var manyCoreCpu = new HardwareSnapshot(
            "Linux",
            "x86_64",
            "test cpu",
            16,
            16,
            32768,
            12000,
            20,
            20,
            100000,
            Array.Empty<GpuInfo>(),
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);
        Assert.Equal("qwen35-9b-q4km", PinnedModelCatalog.RecommendedArtifact(manyCoreCpu).Id);

        var strongGpu = manyCoreCpu with
        {
            CpuCoresPhysical = 8,
            CpuCoresLogical = 8,
            Gpus = [new GpuInfo("test gpu", "nvidia", 8192, 1024, 10, "nvidia-driver")],
        };
        Assert.Equal("qwen35-9b-q4km", PinnedModelCatalog.RecommendedArtifact(strongGpu).Id);
    }

    [Fact]
    public void CatalogAdvisorFallsBackToArtifactThatFitsCurrentlyAvailableMemory()
    {
        var hardware = new HardwareSnapshot(
            "Linux",
            "x86_64",
            "test cpu",
            8,
            8,
            32768,
            4096,
            20,
            20,
            100000,
            Array.Empty<GpuInfo>(),
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);

        Assert.Equal(4, PinnedModelCatalog.RecommendedModelLevel(hardware));
        Assert.Equal("qwen35-2b-q4km", PinnedModelCatalog.RecommendedArtifact(hardware).Id);
    }

    [Fact]
    public void CatalogAdvisorPrefersQ4MoeOnStrongHybridHardware()
    {
        var hardware = new HardwareSnapshot(
            "Linux",
            "x86_64",
            "test cpu",
            16,
            16,
            32768,
            30000,
            20,
            20,
            100000,
            [new GpuInfo("test gpu", "nvidia", 16384, 1024, 10, "nvidia-driver")],
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);

        Assert.Equal(5, PinnedModelCatalog.RecommendedModelLevel(hardware));
        Assert.Equal("qwen4-35b-a3b-q4km", PinnedModelCatalog.RecommendedArtifact(hardware).Id);
    }

    [Fact]
    public void CatalogAdvisorUsesQ2MoeBeforeDenseFallbackWhenHybridBudgetFits()
    {
        var hardware = new HardwareSnapshot(
            "Linux",
            "x86_64",
            "test cpu",
            8,
            8,
            32768,
            30000,
            20,
            20,
            100000,
            [new GpuInfo("test gpu", "nvidia", 8192, 1024, 10, "nvidia-driver")],
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);

        Assert.Equal(4, PinnedModelCatalog.RecommendedModelLevel(hardware));
        Assert.Equal("qwen4-35b-a3b-q2k", PinnedModelCatalog.RecommendedArtifact(hardware).Id);
    }

    [Fact]
    public void ReadyModelSelectorDoesNotLaunchInstalledMoeWhenCurrentMemoryBudgetDoesNotFit()
    {
        var ready = new (PinnedModelArtifact Artifact, string Path)[]
        {
            (PinnedModelCatalog.LightweightQwen, "/models/light.gguf"),
            (PinnedModelCatalog.Qwen4B, "/models/dense4.gguf"),
            (PinnedModelCatalog.Qwen9B, "/models/dense.gguf"),
            (PinnedModelCatalog.Qwen35BQ2, "/models/moe-q2.gguf"),
            (PinnedModelCatalog.Qwen35BQ4, "/models/moe-q4.gguf"),
            (PinnedModelCatalog.Coder7B, "/models/coder.gguf"),
            (PinnedModelCatalog.Glm47Flash, "/models/glm.gguf"),
        };
        var cpuOnly = new HardwareSnapshot("Linux", "x64", "CPU", 8, 8, 32768, 30000, 10, 10, 1000, [], [], DateTimeOffset.UtcNow);
        var hybrid = new HardwareSnapshot("Linux", "x64", "CPU", 16, 16, 32768, 30000, 10, 10, 1000, [new GpuInfo("GPU", "nvidia", 16384, 1000, 10, "nvidia-driver")], [], DateTimeOffset.UtcNow);

        var denseOnly = ready.Where(item => item.Artifact.Id is "qwen35-08b-q4km" or "qwen35-4b-q4km" or "qwen35-9b-q4km").ToArray();
        Assert.Equal("/models/dense4.gguf", ReadyModelSelector.Select(denseOnly, cpuOnly)?.Path);
        Assert.Equal("/models/dense4.gguf", ReadyModelSelector.Select(denseOnly, null)?.Path);
        Assert.Equal("/models/dense4.gguf", ReadyModelSelector.Select(ready, cpuOnly)?.Path);
        Assert.Equal("/models/moe-q4.gguf", ReadyModelSelector.Select(ready, hybrid)?.Path);
        Assert.Equal("/models/moe-q4.gguf", ReadyModelSelector.Select(ready, null)?.Path);
        Assert.Equal("/models/coder.gguf", ReadyModelSelector.Select([(PinnedModelCatalog.Coder7B, "/models/coder.gguf")], hybrid)?.Path);
    }

    [Fact]
    public void CpuMoePlannerEnablesHybridModeOnlyWhenArtifactCannotFitVram()
    {
        var metadata = new GgufMetadata("qwen4moe", "test", 35_000_000_000, 35.0, "Q2_K", 10, 4096, 48);

        var hybrid = CpuMoeLaunchPlanner.Plan(PinnedModelCatalog.Qwen35BQ2, metadata, 99, 4096, 8192);
        var fullVram = CpuMoeLaunchPlanner.Plan(PinnedModelCatalog.Qwen35BQ2, metadata, 99, 4096, 65536);
        var cpuOnly = CpuMoeLaunchPlanner.Plan(PinnedModelCatalog.Qwen35BQ2, metadata, 0, 4096, 8192);

        Assert.True(hybrid.UseCpuMoe);
        Assert.InRange(hybrid.GpuLayers, 1, 48);
        Assert.NotEqual(99, hybrid.GpuLayers);
        Assert.False(fullVram.UseCpuMoe);
        Assert.Equal(99, fullVram.GpuLayers);
        Assert.False(cpuOnly.UseCpuMoe);
        Assert.Equal(0, cpuOnly.GpuLayers);
    }

    [Fact]
    public async Task RuntimeArtifactUpdateExpandsFutureAutomaticModelInventory()
    {
        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[121] ^= 0x44;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf");
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 3.0);
            var handler = new MultiModelHandler(new Dictionary<string, byte[]>
            {
                [small.Url] = smallBytes,
                [large.Url] = largeBytes,
            });
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, [small]);

            service.UpdateArtifacts([small, large]);
            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);

            Assert.True(service.TryGetReadyModel(out var selected));
            Assert.Equal(Path.Combine(directory, "models", large.FileName), selected);
            Assert.Equal(2, handler.Calls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task StartupQueueInstallsFallbackAndRecommendedArtifactThenSelectsHigherTier()
    {
        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf");
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 3.0);
            var handler = new MultiModelHandler(new Dictionary<string, byte[]>
            {
                [small.Url] = smallBytes,
                [large.Url] = largeBytes,
            });
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, [small, large]);

            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);

            Assert.True(service.TryGetReadyModel(out var selected));
            Assert.Equal(Path.Combine(directory, "models", large.FileName), selected);
            Assert.True(File.Exists(Path.Combine(directory, "models", small.FileName)));
            Assert.True(File.Exists(Path.Combine(directory, "models", large.FileName)));
            Assert.Equal(2, handler.Calls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalProviderRejectsIncompleteManualMultipartModelBeforeLaunch()
    {
        var directory = CreateTempDirectory();
        try
        {
            var modelPath = Path.Combine(directory, "manual-moe-00001-of-00002.gguf");
            await File.WriteAllBytesAsync(modelPath, CreateModelBytes(4096));
            var settings = new JsonObject
            {
                ["model_selection_mode"] = "manual",
                ["model_path"] = modelPath,
                ["llama_bin_dir"] = string.Empty,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"));

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None));

            Assert.Contains("Multipart GGUF неполон", error.UserMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalProviderRejectsAuxiliaryManualMultipartShardBeforeLaunch()
    {
        var directory = CreateTempDirectory();
        try
        {
            var modelPath = Path.Combine(directory, "manual-moe-00002-of-00002.gguf");
            await File.WriteAllBytesAsync(modelPath, CreateModelBytes(4096));
            var settings = new JsonObject
            {
                ["model_selection_mode"] = "manual",
                ["model_path"] = modelPath,
                ["llama_bin_dir"] = string.Empty,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"));

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None));

            Assert.Contains("auxiliary", error.UserMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalProviderAcceptsCompleteManualMultipartShapeBeforeRuntimePreflight()
    {
        var directory = CreateTempDirectory();
        try
        {
            var modelPath = Path.Combine(directory, "manual-moe-00001-of-00002.gguf");
            await File.WriteAllBytesAsync(modelPath, CreateModelBytes(4096));
            await File.WriteAllBytesAsync(Path.Combine(directory, "manual-moe-00002-of-00002.gguf"), CreatePlainBytes(1024, 31));
            var settings = new JsonObject
            {
                ["model_selection_mode"] = "manual",
                ["model_path"] = modelPath,
                ["llama_bin_dir"] = string.Empty,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"));

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None));

            Assert.Contains("llama.cpp runtime", error.UserMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("Multipart GGUF неполон", error.UserMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalProviderCanUseCompletedCatalogModelWhenStartupInventoryMissedIt()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var targetDirectory = Path.Combine(directory, "models");
            Directory.CreateDirectory(targetDirectory);
            await File.WriteAllBytesAsync(Path.Combine(targetDirectory, artifact.FileName), bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(bytes)), directory, artifact);
            service.EnsureStarted();
            await WaitForReadyAsync(service);

            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["hardware_profile"] = new JsonObject
                {
                    ["selected_model_path"] = Path.Combine(directory, "missing-auto-model.gguf"),
                },
                ["llama_bin_dir"] = string.Empty,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service);

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));

            Assert.Contains("llama.cpp runtime", error.UserMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }



    [Fact]
    public async Task LocalProviderDoesNotDowngradeLargerAutoModelButUpgradesToLargerCatalogArtifact()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf");
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 3.0);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            await File.WriteAllBytesAsync(Path.Combine(models, large.FileName), largeBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, [small, large]);
            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);

            var customPath = Path.Combine(directory, "custom.gguf");
            await File.WriteAllBytesAsync(customPath, CreateModelBytes(4096));
            var lightweightChoice = await LaunchModelPathAsync(directory, service, customPath, 9.0, ReasoningMode.StrongLocal);
            Assert.Equal(customPath, lightweightChoice);

            var catalogChoice = await LaunchModelPathAsync(directory, service, customPath, 0.8, ReasoningMode.StrongLocal);
            Assert.Equal(Path.Combine(models, large.FileName), catalogChoice);

            var unconfidentLargeCustomChoice = await LaunchModelPathAsync(directory, service, customPath, 9.0, ReasoningMode.StrongLocal, autoFitConfident: false);
            Assert.Equal(Path.Combine(models, large.FileName), unconfidentLargeCustomChoice);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FastLaneUsesLightweightPinnedArtifactWhileStrongLaneUsesLargerArtifact()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf", paramsB: 2.0);
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 3.0);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            await File.WriteAllBytesAsync(Path.Combine(models, large.FileName), largeBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, [small, large]);
            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);
            var autoPath = Path.Combine(directory, "custom-main.gguf");
            await File.WriteAllBytesAsync(autoPath, CreateModelBytes(4096));

            string[] fastArguments = [];
            string[] strongArguments = [];
            Assert.Equal(Path.Combine(models, small.FileName), await LaunchModelPathAsync(directory, service, autoPath, 4.0, ReasoningMode.FastLocal, inspectArguments: args => fastArguments = args));
            Assert.Equal(Path.Combine(models, large.FileName), await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.StrongLocal, inspectArguments: args => strongArguments = args));
            Assert.Equal("8092", ArgumentAfter(fastArguments, "--port"));
            Assert.Equal("4096", ArgumentAfter(fastArguments, "-c"));
            Assert.Equal("8091", ArgumentAfter(strongArguments, "--port"));
            Assert.Equal("8192", ArgumentAfter(strongArguments, "-c"));

            var manualFastPath = Path.Combine(directory, "manual-fast.gguf");
            await File.WriteAllBytesAsync(manualFastPath, CreateModelBytes(4096));
            Assert.Equal(manualFastPath, await LaunchModelPathAsync(directory, service, autoPath, 4.0, ReasoningMode.FastLocal, manualFastPath));
            Assert.Equal(Path.Combine(models, large.FileName), await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.FastLocal, fastEnabled: false));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }


    [Fact]
    public async Task MissingModelDoesNotAutoDownloadWhenSettingIsAbsent()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var handler = new StaticModelHandler(bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, artifact);
            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["llama_bin_dir"] = string.Empty,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service);

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));

            Assert.Contains("настройки моделей", error.UserMessage, StringComparison.Ordinal);
            Assert.Equal(ModelDownloadStatus.Idle, service.Snapshot.Status);
            Assert.Equal(0, handler.Calls);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AutomaticFastLaneSkipsSubTwoBModelEvenForFreeFormButManualChoiceStaysAuthoritative()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf", paramsB: 0.8);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, small);
            service.EnsureStarted();
            await WaitForReadyAsync(service);
            var autoPath = Path.Combine(directory, "custom-main.gguf");
            await File.WriteAllBytesAsync(autoPath, CreateModelBytes(4096));

            Assert.Equal(autoPath, await LaunchModelPathAsync(directory, service, autoPath, 4.0, ReasoningMode.FastLocal));

            var manualFastPath = Path.Combine(directory, "manual-fast.gguf");
            await File.WriteAllBytesAsync(manualFastPath, CreateModelBytes(4096));
            Assert.Equal(manualFastPath, await LaunchModelPathAsync(directory, service, autoPath, 4.0, ReasoningMode.FastLocal, manualFastPath));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AutomaticFastLaneSkipsSubThreeBModelForStructuredOutputButManualChoiceStaysAuthoritative()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf", paramsB: 0.8);
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 3.0);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            await File.WriteAllBytesAsync(Path.Combine(models, large.FileName), largeBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, [small, large]);
            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);
            var autoPath = Path.Combine(directory, "custom-main.gguf");
            await File.WriteAllBytesAsync(autoPath, CreateModelBytes(4096));
            var structuredRequest = new ReasoningRequest("question", ReasoningMode.FastLocal, false, false, ResponseJsonSchema: """{"type":"object"}""");

            Assert.Equal(
                Path.Combine(models, large.FileName),
                await LaunchModelPathAsync(directory, service, autoPath, 9.0, ReasoningMode.FastLocal, request: structuredRequest));

            var manualFastPath = Path.Combine(directory, "manual-fast.gguf");
            await File.WriteAllBytesAsync(manualFastPath, CreateModelBytes(4096));
            Assert.Equal(
                manualFastPath,
                await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.FastLocal, manualFastPath, request: structuredRequest));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FastLaneUsesLightestReadyArtifactWhenAbsoluteLightestIsNotInstalled()
    {
        var directory = CreateTempDirectory();
        try
        {
            var missingSmallBytes = CreateModelBytes(4096);
            var mediumBytes = CreateModelBytes(4096);
            mediumBytes[120] ^= 0x33;
            var missingSmall = Artifact(missingSmallBytes, id: "missing-small", level: 1, fileName: "missing-small.gguf", paramsB: 0.8) with { AlwaysInstall = false };
            var medium = Artifact(mediumBytes, id: "medium-model", level: 2, fileName: "medium-model.gguf", paramsB: 2.0) with { AlwaysInstall = false };
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, medium.FileName), mediumBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(mediumBytes)), directory, [missingSmall, medium]);
            var mediumPath = Path.Combine(models, medium.FileName);
            var validation = await service.ValidateCatalogCandidateAsync(mediumPath, TestContext.Current.CancellationToken);
            Assert.True(validation.Trusted, validation.Error);

            Assert.True(service.TryGetFastestReadyModel(out var fastPath, out var artifact));
            Assert.Equal(Path.Combine(models, medium.FileName), fastPath);
            Assert.Equal("medium-model", artifact!.Id);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LargeRequestExpandsFastLaneContextWithinHardwareAndModelBounds()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var modelBytes = CreateModelBytes(4096, contextLength: 16384);
            var artifact = Artifact(modelBytes, id: "wide-context-model", level: 1, fileName: "wide-context-model.gguf");
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var autoPath = Path.Combine(models, artifact.FileName);
            await File.WriteAllBytesAsync(autoPath, modelBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(modelBytes)), directory, artifact);
            service.EnsureStarted();
            await WaitForReadyAsync(service);
            var hardware = new HardwareSnapshot("Linux", "x86_64", "test cpu", 8, 8, 32768, 24000, 20, 20, 100000, [], [], DateTimeOffset.UtcNow);
            string[] arguments = [];
            var request = new ReasoningRequest(new string('ы', 5000), ReasoningMode.FastLocal, false, false, MaxTokens: 4096);

            _ = await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.FastLocal, inspectArguments: args => arguments = args, hardwareSnapshot: hardware, request: request);

            Assert.Equal("9672", ArgumentAfter(arguments, "-c"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CatalogMoeRuntimeLaunchUsesCpuMoeAndBoundedGpuLayerEstimate()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var primary = CreateModelBytes(4096);
            var second = CreatePlainBytes(1536, 21);
            var third = CreatePlainBytes(1024, 77);
            var artifact = MultipartArtifact(primary, second, third, filePrefix: "Qwen4-35B-A3B-Q2_K");
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, artifact.FileParts[0].FileName), primary);
            await File.WriteAllBytesAsync(Path.Combine(models, artifact.FileParts[1].FileName), second);
            await File.WriteAllBytesAsync(Path.Combine(models, artifact.FileParts[2].FileName), third);
            using var service = new PinnedModelDownloadService(new HttpClient(new MultiModelHandler(MultipartResponses(artifact, primary, second, third))), directory, artifact);
            service.EnsureStarted();
            await WaitForReadyAsync(service);

            var runtime = Path.Combine(directory, "fake-runtime");
            Directory.CreateDirectory(runtime);
            var argumentsPath = Path.Combine(runtime, "arguments.txt");
            var server = Path.Combine(runtime, "llama-server");
            await File.WriteAllTextAsync(server, "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + argumentsPath + "'\nexit 1\n");
            File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["hardware_profile"] = new JsonObject
                {
                    ["selected_model_path"] = Path.Combine(directory, "missing-auto-model.gguf"),
                },
                ["llama_bin_dir"] = runtime,
                ["fast_model_enabled"] = false,
                ["context_size"] = 4096,
                ["gpu_layers"] = 99,
            };
            var hardware = new HardwareSnapshot("Linux", "x64", "CPU", 16, 16, 32768, 30000, 10, 10, 1000, [new GpuInfo("GPU", "nvidia", 8192, 1000, 10, "nvidia-driver")], [], DateTimeOffset.UtcNow);
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service, hardwareSnapshot: hardware);

            await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None));

            var arguments = await ReadArgumentsWhenWrittenAsync(argumentsPath);
            Assert.Contains("--cpu-moe", arguments);
            var layers = int.Parse(ArgumentAfter(arguments, "-ngl"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(layers, 1, 32);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RuntimeModelSettingsChangeFutureLanesWithoutRestartingProvider()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var strongPath = Path.Combine(directory, "manual-strong.gguf");
            var fastPath = Path.Combine(directory, "manual-fast.gguf");
            var replacementFastPath = Path.Combine(directory, "replacement-fast.gguf");
            var replacementStrongPath = Path.Combine(directory, "replacement-strong.gguf");
            await File.WriteAllBytesAsync(strongPath, CreateModelBytes(4096));
            await File.WriteAllBytesAsync(fastPath, CreateModelBytes(4096));
            await File.WriteAllBytesAsync(replacementFastPath, CreateModelBytes(4096));
            await File.WriteAllBytesAsync(replacementStrongPath, CreateModelBytes(4096));
            var runtime = Path.Combine(directory, "fake-runtime");
            Directory.CreateDirectory(runtime);
            var argumentsPath = Path.Combine(runtime, "arguments.txt");
            var server = Path.Combine(runtime, "llama-server");
            await File.WriteAllTextAsync(server, "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + argumentsPath + "'\nexit 1\n");
            File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var settings = new JsonObject
            {
                ["model_selection_mode"] = "manual",
                ["model_path"] = strongPath,
                ["fast_model_enabled"] = true,
                ["fast_model_path"] = fastPath,
                ["llama_bin_dir"] = runtime,
                ["context_size"] = 4096,
            };
            var runtimeSettings = new RuntimeModelSettings(settings);
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), runtimeModelSettings: runtimeSettings);

            await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));
            Assert.Equal(fastPath, ArgumentAfter(await ReadArgumentsWhenWrittenAsync(argumentsPath), "-m"));

            runtimeSettings.Update(new RuntimeModelSettingsSnapshot("manual", strongPath, fastPath, FastModelEnabled: false));
            await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));
            Assert.Equal(strongPath, ArgumentAfter(await ReadArgumentsWhenWrittenAsync(argumentsPath), "-m"));

            runtimeSettings.Update(new RuntimeModelSettingsSnapshot("manual", strongPath, replacementFastPath, FastModelEnabled: true));
            await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));
            Assert.Equal(replacementFastPath, ArgumentAfter(await ReadArgumentsWhenWrittenAsync(argumentsPath), "-m"));

            runtimeSettings.Update(new RuntimeModelSettingsSnapshot("manual", replacementStrongPath, replacementFastPath, FastModelEnabled: false));
            await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));
            Assert.Equal(replacementStrongPath, ArgumentAfter(await ReadArgumentsWhenWrittenAsync(argumentsPath), "-m"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DisablingFastLaneReclaimsWarmFastServerAfterRuntimeUpdate()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var strongPath = Path.Combine(directory, "manual-strong.gguf");
            var fastPath = Path.Combine(directory, "manual-fast.gguf");
            await File.WriteAllBytesAsync(strongPath, CreateModelBytes(4096));
            await File.WriteAllBytesAsync(fastPath, CreateModelBytes(4096));
            var runtime = Path.Combine(directory, "responsive-runtime");
            var server = await WriteResponsiveFakeServerAsync(runtime);
            var portBase = FindAdjacentFreePortBase();
            var settings = new JsonObject
            {
                ["model_selection_mode"] = "manual",
                ["model_path"] = strongPath,
                ["fast_model_enabled"] = true,
                ["fast_model_path"] = fastPath,
                ["llama_bin_dir"] = runtime,
                ["server_port"] = portBase,
                ["context_size"] = 4096,
            };
            var runtimeSettings = new RuntimeModelSettings(settings);
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), runtimeModelSettings: runtimeSettings);

            var response = await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None);

            Assert.Equal(ReasoningMode.FastLocal, response.ActualMode);
            var fastPort = (portBase + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(FakeServerRunning(server, fastPort));
            runtimeSettings.Update(new RuntimeModelSettingsSnapshot("manual", strongPath, fastPath, FastModelEnabled: false));
            var ownershipDirectory = Path.Combine(directory, "runtime-cache", "server-ownership");
            await WaitForFakeServerExitAndOwnershipReleaseAsync(server, fastPort, ownershipDirectory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task StablePromptPrefixIsSplitIntoSeparateUserMessageForLlamaPromptCache()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var strongPath = Path.Combine(directory, "manual-strong.gguf");
            await File.WriteAllBytesAsync(strongPath, CreateModelBytes(4096));
            var runtime = Path.Combine(directory, "responsive-runtime");
            var server = await WriteResponsiveFakeServerAsync(runtime);
            var settings = new JsonObject
            {
                ["model_selection_mode"] = "manual",
                ["model_path"] = strongPath,
                ["fast_model_enabled"] = false,
                ["llama_bin_dir"] = runtime,
                ["server_port"] = FindAdjacentFreePortBase(),
                ["context_size"] = 4096,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"));
            const string stablePrefix = "stable project context";
            var prompt = stablePrefix + "\n\nЗапрос пользователя:\nчто изменить?";

            var response = await provider.CompleteAsync(
                new ReasoningRequest(prompt, ReasoningMode.FastLocal, false, false, ResponseJsonSchema: """{"type":"object"}""", StablePromptPrefixLength: stablePrefix.Length),
                CancellationToken.None);

            Assert.Equal("ok", response.Text);
            var payload = JsonNode.Parse(await File.ReadAllTextAsync(server + ".last-request", TestContext.Current.CancellationToken))!.AsObject();
            var messages = payload["messages"]!.AsArray();
            Assert.Equal(3, messages.Count);
            Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
            Assert.Equal("user", messages[1]!["role"]!.GetValue<string>());
            Assert.Equal("user", messages[2]!["role"]!.GetValue<string>());
            Assert.Equal(stablePrefix, messages[1]!["content"]!.GetValue<string>());
            Assert.Equal(prompt[stablePrefix.Length..], messages[2]!["content"]!.GetValue<string>());
            Assert.Equal(prompt, messages[1]!["content"]!.GetValue<string>() + messages[2]!["content"]!.GetValue<string>());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task FastLaneFallsBackToPrimaryLaneWhenOnlyLightweightModelExists()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf");
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, small);
            service.EnsureStarted();
            await WaitForReadyAsync(service);
            var autoPath = Path.Combine(models, small.FileName);

            var hardware = new HardwareSnapshot(
                "Linux",
                "x86_64",
                "test cpu",
                8,
                8,
                32768,
                24000,
                20,
                20,
                100000,
                Array.Empty<GpuInfo>(),
                Array.Empty<string>(),
                DateTimeOffset.UtcNow);
            string[] arguments = [];
            var selected = await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.FastLocal, inspectArguments: args => arguments = args, hardwareSnapshot: hardware, inferenceThreads: 4);

            Assert.Equal(autoPath, selected);
            Assert.Equal("8091", ArgumentAfter(arguments, "--port"));
            Assert.Equal("8192", ArgumentAfter(arguments, "-c"));
            Assert.Equal("1", ArgumentAfter(arguments, "--parallel"));
            Assert.Equal("4", ArgumentAfter(arguments, "--threads"));
            Assert.Equal("8", ArgumentAfter(arguments, "--threads-batch"));

            string[] pressuredArguments = [];
            var pressuredHardware = hardware with { CpuPercent = 90 };
            _ = await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.FastLocal, inspectArguments: args => pressuredArguments = args, hardwareSnapshot: pressuredHardware, inferenceThreads: 4);
            Assert.Equal("4", ArgumentAfter(pressuredArguments, "--threads-batch"));

            string[] overrideArguments = [];
            _ = await LaunchModelPathAsync(directory, service, autoPath, 0.8, ReasoningMode.FastLocal, inspectArguments: args => overrideArguments = args, hardwareSnapshot: pressuredHardware, inferenceThreads: 4, inferenceBatchThreads: 6);
            Assert.Equal("6", ArgumentAfter(overrideArguments, "--threads-batch"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task DistinctFastAndStrongLanesRemainWarmIndependently()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf", paramsB: 2.0);
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 3.0);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            await File.WriteAllBytesAsync(Path.Combine(models, large.FileName), largeBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, [small, large]);
            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);

            var runtime = Path.Combine(directory, "responsive-runtime");
            var server = await WriteResponsiveFakeServerAsync(runtime);
            var autoPath = Path.Combine(models, small.FileName);
            var portBase = FindAdjacentFreePortBase();
            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["hardware_profile"] = new JsonObject
                {
                    ["selected_model_path"] = autoPath,
                    ["selected_model_params_b"] = 0.8,
                },
                ["llama_bin_dir"] = runtime,
                ["server_port"] = portBase,
            };
            using (var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service))
            {
                var fast = await provider.CompleteAsync(new ReasoningRequest("fast", ReasoningMode.FastLocal, false, false), CancellationToken.None);
                var strong = await provider.CompleteAsync(new ReasoningRequest("strong", ReasoningMode.StrongLocal, false, false), CancellationToken.None);

                Assert.Equal(ReasoningMode.FastLocal, fast.ActualMode);
                Assert.Equal(ReasoningMode.StrongLocal, strong.ActualMode);
                Assert.True(FakeServerRunning(server, (portBase + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                Assert.True(FakeServerRunning(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            Assert.False(FakeServerRunning(server, (portBase + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.False(FakeServerRunning(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ExpandedContextServerIsReusedForSmallerRequestsWithoutOscillatingRestart()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096, contextLength: 16384);
            var largeBytes = CreateModelBytes(4096, contextLength: 16384);
            largeBytes[^1] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-wide-model", level: 1, fileName: "small-wide-model.gguf");
            var large = Artifact(largeBytes, id: "large-wide-model", level: 3, fileName: "large-wide-model.gguf", paramsB: 3.0);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            await File.WriteAllBytesAsync(Path.Combine(models, small.FileName), smallBytes);
            await File.WriteAllBytesAsync(Path.Combine(models, large.FileName), largeBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(smallBytes)), directory, [small, large]);
            service.EnsureStarted();
            await WaitForArtifactAsync(service, large.Id);

            var runtime = Path.Combine(directory, "responsive-runtime");
            var server = await WriteResponsiveFakeServerAsync(runtime);
            var autoPath = Path.Combine(models, small.FileName);
            var portBase = FindAdjacentFreePortBase();
            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["hardware_profile"] = new JsonObject
                {
                    ["selected_model_path"] = autoPath,
                    ["selected_model_params_b"] = 0.8,
                },
                ["llama_bin_dir"] = runtime,
                ["server_port"] = portBase,
                ["context_size"] = 4096,
            };
            var hardware = new HardwareSnapshot("Linux", "x86_64", "test cpu", 8, 8, 32768, 24000, 20, 20, 100000, [], [], DateTimeOffset.UtcNow);
            using (var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service, severeMemoryPressureProbe: () => false, hardwareSnapshot: hardware))
            {
                var largeResponse = await provider.CompleteAsync(new ReasoningRequest(new string('ы', 5000), ReasoningMode.FastLocal, false, false, MaxTokens: 4096), CancellationToken.None);
                var smallResponse = await provider.CompleteAsync(new ReasoningRequest("small", ReasoningMode.FastLocal, false, false), CancellationToken.None);

                Assert.Equal("ok", largeResponse.Text);
                Assert.Equal("ok", smallResponse.Text);
            }

            var launches = await File.ReadAllLinesAsync(server + ".launches", TestContext.Current.CancellationToken);
            Assert.Single(launches);
            Assert.Contains("-c 9672", launches[0], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task IdleHiddenServerProcessIsReclaimedAfterConfiguredTimeout()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var modelPath = Path.Combine(models, artifact.FileName);
            await File.WriteAllBytesAsync(modelPath, bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(bytes)), directory, artifact);
            service.EnsureStarted();
            await WaitForReadyAsync(service);
            var runtime = Path.Combine(directory, "idle-runtime");
            var server = await WriteResponsiveFakeServerAsync(runtime);
            var portBase = FindAdjacentFreePortBase();
            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["hardware_profile"] = new JsonObject
                {
                    ["selected_model_path"] = modelPath,
                    ["selected_model_params_b"] = 0.8,
                    ["model_fit_confident"] = true,
                },
                ["llama_bin_dir"] = runtime,
                ["server_port"] = portBase,
                ["server_kill_idle"] = 1,
                ["server_pressure_kill_idle"] = 0,
                ["kill_only_when_window_hidden"] = true,
            };
            using (var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service, isWindowVisible: () => false, severeMemoryPressureProbe: () => false, reclaimCheckInterval: TimeSpan.FromMilliseconds(30)))
            {
                await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None);
                Assert.True(FakeServerRunning(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                await WaitForFakeServerExitAsync(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var restarted = await provider.CompleteAsync(new ReasoningRequest("after idle", ReasoningMode.StrongLocal, false, false), CancellationToken.None);
                Assert.Equal("ok", restarted.Text);
            }

            Assert.False(FakeServerRunning(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task SevereMemoryPressureReclaimsVisibleIdleServerEarlier()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var modelPath = Path.Combine(models, artifact.FileName);
            await File.WriteAllBytesAsync(modelPath, bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(bytes)), directory, artifact);
            service.EnsureStarted();
            await WaitForReadyAsync(service);
            var runtime = Path.Combine(directory, "pressure-runtime");
            var server = await WriteResponsiveFakeServerAsync(runtime);
            var portBase = FindAdjacentFreePortBase();
            var settings = new JsonObject
            {
                ["model_path"] = string.Empty,
                ["hardware_profile"] = new JsonObject
                {
                    ["selected_model_path"] = modelPath,
                    ["selected_model_params_b"] = 0.8,
                    ["model_fit_confident"] = true,
                },
                ["llama_bin_dir"] = runtime,
                ["server_port"] = portBase,
                ["server_kill_idle"] = 300,
                ["server_pressure_kill_idle"] = 1,
                ["kill_only_when_window_hidden"] = true,
            };
            using (var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service, isWindowVisible: () => true, severeMemoryPressureProbe: () => true, reclaimCheckInterval: TimeSpan.FromMilliseconds(30)))
            {
                await provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.StrongLocal, false, false), CancellationToken.None);
                Assert.True(FakeServerRunning(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                await WaitForFakeServerExitAsync(server, portBase.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task UserCancelStopsAutomaticRestartUntilUserExplicitlyNeedsLocalModel()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new BlockingModelHandler()), directory, artifact);

            service.EnsureStarted();
            await WaitForStatusAsync(service, ModelDownloadStatus.Running);
            service.Cancel();
            await WaitForStatusAsync(service, ModelDownloadStatus.Idle);

            Assert.False(service.EnsureStarted());
            Assert.True(service.EnsureStarted(userInitiated: true));
            service.Cancel();
            await WaitForStatusAsync(service, ModelDownloadStatus.Idle);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ReadOnlyCatalogValidationDoesNotRegisterModelForRouting()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var candidate = Path.Combine(directory, artifact.FileName);
            await File.WriteAllBytesAsync(candidate, bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(bytes)), directory, artifact);

            var readOnly = await service.ValidateCatalogCandidateReadOnlyAsync(candidate, CancellationToken.None);

            Assert.True(readOnly.Trusted);
            Assert.False(service.TryGetReadyModel(out _));
            var registering = await service.ValidateCatalogCandidateAsync(candidate, CancellationToken.None);
            Assert.True(registering.Trusted);
            Assert.True(service.TryGetReadyModel(out _));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ReconfigurationCancelDoesNotBlockFutureCatalogDownload()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new BlockingModelHandler()), directory, artifact);

            service.EnsureStarted();
            await WaitForStatusAsync(service, ModelDownloadStatus.Running);
            service.CancelForReconfiguration();
            await WaitForStatusAsync(service, ModelDownloadStatus.Idle);

            Assert.Contains("изменения настроек модели", service.Snapshot.Message, StringComparison.Ordinal);
            for (var attempt = 0; attempt < 40 && service.Snapshot.Status != ModelDownloadStatus.Running; attempt++)
            {
                service.EnsureStarted();
                await Task.Delay(25);
            }

            Assert.Equal(ModelDownloadStatus.Running, service.Snapshot.Status);
            service.Cancel();
            await WaitForStatusAsync(service, ModelDownloadStatus.Idle);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalProviderRejectsCatalogNamedModelWithWrongPinnedHash()
    {
        var directory = CreateTempDirectory();
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = Artifact(bytes);
            var foreign = CreateModelBytes(4096);
            foreign[123] ^= 0x55;
            Directory.CreateDirectory(Path.Combine(directory, "models"));
            var target = Path.Combine(directory, "models", artifact.FileName);
            await File.WriteAllBytesAsync(target, foreign);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(bytes)), directory, artifact);
            var settings = new JsonObject
            {
                ["model_path"] = target,
                ["llama_bin_dir"] = string.Empty,
            };
            using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service);

            var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("question", ReasoningMode.FastLocal, false, false), CancellationToken.None));

            Assert.Contains("cryptographic integrity", error.UserMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static async Task<string[]> ReadArgumentsWhenWrittenAsync(string path)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (File.Exists(path))
            {
                var lines = await File.ReadAllLinesAsync(path);
                if (lines.Length != 0)
                {
                    return lines;
                }
            }

            await Task.Delay(20);
        }

        return await File.ReadAllLinesAsync(path);
    }

    private static async Task<string> LaunchModelPathAsync(string directory, PinnedModelDownloadService service, string autoPath, double autoParams, ReasoningMode mode, string? manualFastPath = null, bool fastEnabled = true, Action<string[]>? inspectArguments = null, bool autoFitConfident = true, HardwareSnapshot? hardwareSnapshot = null, int? inferenceThreads = null, int? inferenceBatchThreads = null, ReasoningRequest? request = null)
    {
        var runtime = Path.Combine(directory, "fake-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        var argumentsPath = Path.Combine(runtime, "arguments.txt");
        var server = Path.Combine(runtime, "llama-server");
        await File.WriteAllTextAsync(server, "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + argumentsPath + "'\nexit 1\n");
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var settings = new JsonObject
        {
            ["model_path"] = string.Empty,
            ["hardware_profile"] = new JsonObject
            {
                ["selected_model_path"] = autoPath,
                ["selected_model_params_b"] = autoParams,
                ["model_fit_confident"] = autoFitConfident,
            },
            ["llama_bin_dir"] = runtime,
            ["fast_model_enabled"] = fastEnabled,
            ["fast_model_path"] = manualFastPath ?? string.Empty,
            ["context_size"] = 8192,
        };
        if (inferenceThreads is not null)
        {
            settings["inference_threads"] = inferenceThreads.Value;
        }

        if (inferenceBatchThreads is not null)
        {
            settings["inference_batch_threads"] = inferenceBatchThreads.Value;
        }

        using var provider = new LocalLlamaReasoningProvider(new HttpClient(), settings, new LlamaRuntimeInstaller(new HttpClient()), Path.Combine(directory, "runtime-cache"), service, severeMemoryPressureProbe: () => false, hardwareSnapshot: hardwareSnapshot);
        await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(request ?? new ReasoningRequest("question", mode, false, false), CancellationToken.None));
        var lines = await ReadArgumentsWhenWrittenAsync(argumentsPath);
        inspectArguments?.Invoke(lines);
        var modelIndex = Array.IndexOf(lines, "-m");
        Assert.True(modelIndex >= 0 && modelIndex + 1 < lines.Length);
        return lines[modelIndex + 1];
    }

    private static async Task<string> WriteResponsiveFakeServerAsync(string runtime)
    {
        Directory.CreateDirectory(runtime);
        var server = Path.Combine(runtime, "llama-server");
        await File.WriteAllTextAsync(server, """
            #!/usr/bin/python3
            import http.server, sys
            with open(sys.argv[0] + ".launches", "a", encoding="utf-8") as launches:
                launches.write(" ".join(sys.argv[1:]) + "\n")
            port = 8091
            for i, arg in enumerate(sys.argv):
                if arg == "--port" and i + 1 < len(sys.argv):
                    port = int(sys.argv[i + 1])
            class Handler(http.server.BaseHTTPRequestHandler):
                protocol_version = "HTTP/1.1"
                def do_GET(self):
                    body = b"ok"
                    self.send_response(200)
                    self.send_header("Content-Length", str(len(body)))
                    self.send_header("Connection", "close")
                    self.end_headers()
                    self.wfile.write(body)
                    self.close_connection = True
                def do_POST(self):
                    request_body = bytearray()
                    if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
                        while True:
                            size = int(self.rfile.readline().strip().split(b";")[0], 16)
                            if size == 0:
                                while self.rfile.readline() not in (b"\r\n", b"\n", b""):
                                    pass
                                break
                            request_body.extend(self.rfile.read(size))
                            self.rfile.read(2)
                    else:
                        request_body.extend(self.rfile.read(int(self.headers.get("Content-Length", "0"))))
                    with open(sys.argv[0] + ".last-request", "wb") as capture:
                        capture.write(request_body)
                    body = b'{"choices":[{"message":{"content":"ok"}}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}'
                    self.send_response(200)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    self.send_header("Connection", "close")
                    self.end_headers()
                    self.wfile.write(body)
                    self.close_connection = True
                def log_message(self, format, *args):
                    pass
            http.server.ThreadingHTTPServer(("127.0.0.1", port), Handler).serve_forever()
            """);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return server;
    }

    private static async Task WaitForFakeServerExitAsync(string server, string port)
    {
        for (var i = 0; i < 500; i++)
        {
            if (!FakeServerRunning(server, port))
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("idle llama-server process was not reclaimed");
    }

    private static async Task WaitForFakeServerExitAndOwnershipReleaseAsync(string server, string port, string ownershipDirectory)
    {
        for (var i = 0; i < 500; i++)
        {
            if (!FakeServerRunning(server, port) && !OwnershipFilesPresent(ownershipDirectory))
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("idle llama-server process or ownership evidence was not reclaimed");
    }

    private static bool OwnershipFilesPresent(string ownershipDirectory)
    {
        try
        {
            return Directory.Exists(ownershipDirectory) && Directory.EnumerateFiles(ownershipDirectory, "*.json").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static int FindAdjacentFreePortBase()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var strongListener = new TcpListener(IPAddress.Loopback, 0);
            strongListener.Start();
            var portBase = ((System.Net.IPEndPoint)strongListener.LocalEndpoint).Port;
            if (portBase >= 65535)
            {
                strongListener.Stop();
                continue;
            }

            try
            {
                using var fastListener = new TcpListener(IPAddress.Loopback, portBase + 1);
                fastListener.Start();
                fastListener.Stop();
                strongListener.Stop();
                return portBase;
            }
            catch (SocketException)
            {
                strongListener.Stop();
            }
        }

        throw new InvalidOperationException("Could not allocate adjacent loopback test ports.");
    }

    private static bool FakeServerRunning(string server, string port)
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var commandLine = File.ReadAllText("/proc/" + process.Id + "/cmdline");
                if (commandLine.Contains(server, StringComparison.Ordinal) && commandLine.Contains("--port\0" + port + "\0", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        return false;
    }

    private static string ArgumentAfter(string[] arguments, string name)
    {
        var index = Array.IndexOf(arguments, name);
        Assert.True(index >= 0 && index + 1 < arguments.Length);
        return arguments[index + 1];
    }


    [Fact]
    public async Task EnsureArtifactStartedDownloadsOnlyRequestedCatalogArtifact()
    {
        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf", paramsB: 2.0);
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 4.0);
            var handler = new MultiModelHandler(new Dictionary<string, byte[]>
            {
                [small.Url] = smallBytes,
                [large.Url] = largeBytes,
            });
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, [small, large]);

            Assert.True(service.EnsureArtifactStarted(large.Id));
            await WaitForArtifactAsync(service, large.Id);

            Assert.True(File.Exists(Path.Combine(directory, "models", large.FileName)));
            Assert.False(File.Exists(Path.Combine(directory, "models", small.FileName)));
            Assert.Equal(1, handler.Calls);
            Assert.True(service.ReadyModels().Any(item => item.Artifact.Id == large.Id));
            Assert.False(service.ReadyModels().Any(item => item.Artifact.Id == small.Id));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task ValidatedCatalogModelRemainsReadyEvenOutsideCurrentAutomaticArtifactSet()
    {
        var directory = CreateTempDirectory();
        try
        {
            var automaticBytes = CreateModelBytes(4096);
            var manualBytes = CreateModelBytes(4096);
            manualBytes[121] ^= 0x44;
            var automatic = Artifact(automaticBytes, id: "automatic-model", level: 1, fileName: "automatic-model.gguf", paramsB: 2.0);
            var manual = Artifact(manualBytes, id: "manual-catalog-model", level: 3, fileName: "manual-catalog-model.gguf", paramsB: 4.0);
            var models = Path.Combine(directory, "models");
            Directory.CreateDirectory(models);
            var manualPath = Path.Combine(models, manual.FileName);
            await File.WriteAllBytesAsync(manualPath, manualBytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(automaticBytes)), directory, [automatic, manual]);

            var validation = await service.ValidateCatalogCandidateAsync(manualPath, TestContext.Current.CancellationToken);

            Assert.True(validation.Trusted, validation.Error);
            service.UpdateArtifacts([automatic]);
            Assert.Contains(service.ReadyModels(), item => item.Artifact.Id == manual.Id && item.Path == manualPath);
            Assert.True(service.TryGetReadyModel(out var selected, out var artifact));
            Assert.Equal(manualPath, selected);
            Assert.Equal(manual.Id, artifact!.Id);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalModelManagerStartsExplicitInstallAndReportsReadyCatalogState()
    {
        var directory = CreateTempDirectory();
        try
        {
            var smallBytes = CreateModelBytes(4096);
            var largeBytes = CreateModelBytes(4096);
            largeBytes[120] ^= 0x33;
            var small = Artifact(smallBytes, id: "small-model", level: 1, fileName: "small-model.gguf", paramsB: 2.0);
            var large = Artifact(largeBytes, id: "large-model", level: 3, fileName: "large-model.gguf", paramsB: 4.0);
            var handler = new MultiModelHandler(new Dictionary<string, byte[]>
            {
                [small.Url] = smallBytes,
                [large.Url] = largeBytes,
            });
            using var service = new PinnedModelDownloadService(new HttpClient(handler), directory, [small, large]);
            var hardware = new HardwareSnapshot("Linux", "x86_64", "test cpu", 8, 8, 32768, 30000, 20, 20, 100000, [], [], DateTimeOffset.UtcNow);
            var manager = new LocalModelManager(service, hardware, [small, large], small);

            var install = manager.Install(large.Id);
            Assert.True(install.Accepted);
            Assert.True(install.Started);
            await WaitForArtifactAsync(service, large.Id);
            var repeat = manager.Install(large.Id);
            Assert.True(repeat.AlreadyReady);

            var catalog = manager.GetCatalog();
            var largeItem = catalog.Items.Single(item => item.Id == large.Id);
            var smallItem = catalog.Items.Single(item => item.Id == small.Id);
            Assert.Equal("ready", largeItem.InstallState);
            Assert.True(largeItem.ValidatedReady);
            Assert.True(largeItem.FilePresent);
            Assert.True(largeItem.SizeMatches);
            Assert.Equal("fits", largeItem.Fit);
            Assert.Equal("not-installed", smallItem.InstallState);
            Assert.False(smallItem.FilePresent);
            Assert.Equal(small.Id, catalog.RecommendedModelId);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void LocalModelManagerDistinguishesFitPartialAndDoesNotFitWarnings()
    {
        var directory = CreateTempDirectory();
        try
        {
            static PinnedModelArtifact MetadataArtifact(string id, long sizeBytes, double paramsB, int level) => new(
                id,
                level,
                id,
                "test",
                id + ".gguf",
                "https://example.invalid/" + id + ".gguf",
                sizeBytes,
                new string('a', 64),
                paramsB,
                false);
            var small = MetadataArtifact("small", 1024L * 1024 * 1024, 2.0, 1);
            var large = MetadataArtifact("large", 6L * 1024 * 1024 * 1024, 9.0, 3);
            var huge = MetadataArtifact("huge", 30L * 1024 * 1024 * 1024, 35.0, 5);
            using var service = new PinnedModelDownloadService(new HttpClient(), directory, [small]);
            var gpu = new GpuInfo("test gpu", "test", 4096, 512, 20, "test");
            var hardware = new HardwareSnapshot("Linux", "x86_64", "test cpu", 8, 8, 8192, 8192, 20, 20, 200000, [gpu], [], DateTimeOffset.UtcNow);
            var manager = new LocalModelManager(service, hardware, [small, large, huge], small);

            var catalog = manager.GetCatalog();

            Assert.Equal("fits", catalog.Items.Single(item => item.Id == small.Id).Fit);
            Assert.Equal("partial", catalog.Items.Single(item => item.Id == large.Id).Fit);
            Assert.Equal("does-not-fit", catalog.Items.Single(item => item.Id == huge.Id).Fit);
            Assert.Contains("не помещается полностью", catalog.Items.Single(item => item.Id == large.Id).FitWarning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static async Task WaitForArtifactAsync(PinnedModelDownloadService service, string artifactId)
    {
        for (var i = 0; i < 500; i++)
        {
            if (service.Snapshot.Status == ModelDownloadStatus.Done && service.Snapshot.ModelId == artifactId)
            {
                return;
            }

            if (service.Snapshot.Status == ModelDownloadStatus.Error)
            {
                throw new InvalidOperationException(service.Snapshot.Message);
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("model artifact download did not finish");
    }

    private static async Task WaitForReadyAsync(PinnedModelDownloadService service)
    {
        for (var i = 0; i < 500; i++)
        {
            if (service.TryGetReadyModel(out _))
            {
                return;
            }

            if (service.Snapshot.Status == ModelDownloadStatus.Error)
            {
                throw new InvalidOperationException(service.Snapshot.Message);
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("model download did not finish");
    }

    private static async Task WaitForStatusAsync(PinnedModelDownloadService service, ModelDownloadStatus status)
    {
        for (var i = 0; i < 500; i++)
        {
            if (service.Snapshot.Status == status)
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("model download status did not arrive");
    }

    private static PinnedModelArtifact MultipartArtifact(byte[] primary, byte[] second, byte[] third, string id = "test-moe", int level = 5, string? filePrefix = null)
    {
        var prefix = filePrefix ?? id;
        var firstName = prefix + "-00001-of-00003.gguf";
        var secondName = prefix + "-00002-of-00003.gguf";
        var thirdName = prefix + "-00003-of-00003.gguf";
        var firstUrl = "https://example.invalid/" + firstName;
        var parts = new[]
        {
            new PinnedModelPart(firstName, firstUrl, primary.Length, Convert.ToHexString(SHA256.HashData(primary)).ToLowerInvariant()),
            new PinnedModelPart(secondName, "https://example.invalid/" + secondName, second.Length, Convert.ToHexString(SHA256.HashData(second)).ToLowerInvariant()),
            new PinnedModelPart(thirdName, "https://example.invalid/" + thirdName, third.Length, Convert.ToHexString(SHA256.HashData(third)).ToLowerInvariant()),
        };
        return new PinnedModelArtifact(
            id,
            level,
            "Test multipart MoE",
            "test",
            firstName,
            firstUrl,
            parts.Sum(part => part.SizeBytes),
            parts[0].Sha256,
            35.0,
            false,
            ActiveParamsB: 3.0,
            MoeGpuWeightRatio: 0.22,
            Parts: parts);
    }

    private static Dictionary<string, byte[]> MultipartResponses(PinnedModelArtifact artifact, byte[] primary, byte[] second, byte[] third) =>
        new()
        {
            [artifact.FileParts[0].Url] = primary,
            [artifact.FileParts[1].Url] = second,
            [artifact.FileParts[2].Url] = third,
        };

    private static byte[] CreatePlainBytes(int size, byte seed)
    {
        var bytes = new byte[size];
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(seed + index % 251);
        }

        return bytes;
    }

    private static PinnedModelArtifact Artifact(byte[] bytes, string id = "test-model", int level = 1, string fileName = "test-model.gguf", double paramsB = 0.8) =>
        new(
            id,
            level,
            "Test GGUF",
            "test",
            fileName,
            "https://example.invalid/" + fileName,
            bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            paramsB,
            true);

    private static byte[] CreateModelBytes(int size, uint contextLength = 4096)
    {
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("GGUF"));
            writer.Write(3u);
            writer.Write(0UL);
            writer.Write(5UL);
            WriteStringValue(writer, "general.architecture", "llama");
            WriteStringValue(writer, "general.name", "Test Model");
            WriteUInt64Value(writer, "general.parameter_count", 800_000_000UL);
            WriteUInt32Value(writer, "llama.context_length", contextLength);
            WriteUInt32Value(writer, "llama.block_count", 32u);
        }

        if (output.Length > size)
        {
            throw new InvalidOperationException("test GGUF header exceeds requested size");
        }

        output.SetLength(size);
        return output.ToArray();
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

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-model-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class BlockingModelHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    private sealed class MultiModelHandler(IReadOnlyDictionary<string, byte[]> responses) : HttpMessageHandler
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, long> _rangeStarts = new(StringComparer.Ordinal);

        public int Calls { get; private set; }

        public long? RangeStartFor(string url)
        {
            lock (_sync)
            {
                return _rangeStarts.TryGetValue(url, out var start) ? start : null;
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (request.RequestUri is null || !responses.TryGetValue(request.RequestUri.ToString(), out var bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var start = request.Headers.Range?.Ranges.FirstOrDefault()?.From;
            if (start is null or 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                });
            }

            lock (_sync)
            {
                _rangeStarts[request.RequestUri.ToString()] = start.Value;
            }

            var content = new ByteArrayContent(bytes[(int)start.Value..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(start.Value, bytes.Length - 1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = content,
            });
        }
    }

    private sealed class InvalidRangeModelHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var start = request.Headers.Range?.Ranges.FirstOrDefault()?.From ?? 0;
            var content = new ByteArrayContent(bytes[(int)start..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(0, bytes.Length - 1, bytes.Length + 1);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = content,
            });
        }
    }

    private sealed class ParallelRangeModelHandler(byte[] bytes, bool truncateFirstResponse = false) : HttpMessageHandler
    {
        private readonly object _sync = new();
        private readonly List<(long Start, long End)> _ranges = [];
        private int _activeRequests;
        private bool _truncatedFirstResponse;

        public int MaxActiveRequests { get; private set; }

        public int Requests { get; private set; }

        public IReadOnlyList<(long Start, long End)> Ranges
        {
            get
            {
                lock (_sync)
                {
                    return _ranges.ToArray();
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var range = request.Headers.Range?.Ranges.Single();
            if (range?.From is null || range.To is null)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            lock (_sync)
            {
                _activeRequests++;
                Requests++;
                MaxActiveRequests = Math.Max(MaxActiveRequests, _activeRequests);
                _ranges.Add((range.From.Value, range.To.Value));
            }

            try
            {
                await Task.Delay(25, cancellationToken);
                var start = (int)range.From.Value;
                var length = (int)(range.To.Value - range.From.Value + 1);
                if (truncateFirstResponse && !_truncatedFirstResponse && range.From.Value == 0)
                {
                    _truncatedFirstResponse = true;
                    length /= 2;
                }

                var content = new ByteArrayContent(bytes[start..(start + length)]);
                content.Headers.ContentRange = new ContentRangeHeaderValue(range.From.Value, range.To.Value, bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = content,
                };
            }
            finally
            {
                lock (_sync)
                {
                    _activeRequests--;
                }
            }
        }
    }

    private sealed class FragmentedModelHandler(byte[] bytes, int firstChunkBytes) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public long? LastRangeStart { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var start = request.Headers.Range?.Ranges.FirstOrDefault()?.From;
            LastRangeStart = start;
            if (start is null or 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes[..firstChunkBytes]),
                });
            }

            var content = new ByteArrayContent(bytes[(int)start.Value..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(start.Value, bytes.Length - 1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = content,
            });
        }
    }

    private sealed class StaticModelHandler(byte[] bytes) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public long? LastRangeStart { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var start = request.Headers.Range?.Ranges.FirstOrDefault()?.From;
            LastRangeStart = start;
            if (start is null or 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                });
            }

            var content = new ByteArrayContent(bytes[(int)start.Value..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(start.Value, bytes.Length - 1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = content,
            });
        }
    }
}
