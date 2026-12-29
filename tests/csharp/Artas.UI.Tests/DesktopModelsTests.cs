using System.Text.Json;
using Artas.Engine;
using Artas.Core.Hardware;
using Artas.Core.Models;
using Artas.Execution.Models;

namespace Artas.UI.Tests;

public sealed class DesktopModelsTests
{
    [Fact]
    public async Task FolderInventoryDiscoversValidGgufAndExposesBoundedScanTruth()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-desktop-models-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        var models = Path.Combine(directory, "models");
        Directory.CreateDirectory(models);
        var modelPath = Path.Combine(models, "manual-scan.gguf");
        await File.WriteAllBytesAsync(modelPath, DesktopModelBridgeTests.CreateValidGguf());
        using var service = new PinnedModelDownloadService(new HttpClient(new BlockingHandler()), data, [PinnedModelCatalog.Qwen2B], modelsDirectory: models);
        using var page = new DesktopModels(Hardware(), new LocalModelInventorySnapshot([], null), models, data, service);
        try
        {
            var result = JsonSerializer.Serialize(await page.ListAsync(folder: models), JsonSerializerOptions.Web);
            Assert.Contains(JsonSerializer.Serialize(modelPath, JsonSerializerOptions.Web), result);
            Assert.Contains("manual-scan.gguf", result);
            Assert.Contains("scanBounded\":true", result);
            Assert.Contains("scanMaxDepth\":8", result);
            Assert.Contains("lastScanAttempted\":false", result);
            Assert.Contains("lastScanPotentiallyIncomplete\":false", result);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task CatalogDownloadUsesSharedRouterAndRejectsParallelTransfer()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-desktop-models-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(directory, "data");
        var models = Path.Combine(directory, "models");
        Directory.CreateDirectory(models);
        using var service = new PinnedModelDownloadService(new HttpClient(new BlockingHandler()), data, [PinnedModelCatalog.Qwen2B], modelsDirectory: models);
        using var page = new DesktopModels(Hardware(), new LocalModelInventorySnapshot([], null), models, data, service);
        try
        {
            page.Download(PinnedModelCatalog.Qwen2B.Id);
            Assert.True(service.Downloading);
            Assert.Throws<InvalidOperationException>(() => page.Download(PinnedModelCatalog.Glm47Flash.Id));
            page.Cancel(scan: false);
        }
        finally
        {
            service.Dispose();
            Directory.Delete(directory, true);
        }

        await Task.CompletedTask;
    }

    [Fact]
    public void DeviceScanReportsCompletedAndCancelledOutcomes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-device-scan-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(directory, "models", "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "scan-target.gguf"), [1, 2, 3]);
        try
        {
            var completed = DesktopModels.FindDirectories([directory], TestContext.Current.CancellationToken);
            Assert.False(completed.StoppedEarly);
            Assert.False(completed.LimitHit);
            Assert.Contains(nested, completed.Directories);

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var stopped = DesktopModels.FindDirectories([directory], cancelled.Token);
            Assert.True(stopped.StoppedEarly);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static HardwareSnapshot Hardware() => new("Linux", "x64", "test cpu", 8, 8, 32768, 30000, 10, 10, 100000, [], [], DateTimeOffset.UtcNow);

    private sealed class BlockingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }
}
