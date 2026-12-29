using System.Text;
using System.Text.Json;
using Artas.Engine;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using Artas.Presentation.ViewModels;

namespace Artas.UI.Tests;

public sealed class DesktopModelBridgeTests
{
    [Fact]
    public async Task ModelCapabilityAndCatalogExposeTruthfulManagementContract()
    {
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
        var models = new FakeLocalModelManager();
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager(), null, models);
        using var empty = JsonDocument.Parse("{}");

        var capability = Serialize(await bridge.RunAsync("models.capability", empty.RootElement, 0));
        Assert.Contains("\"available\":true", capability);
        Assert.Contains("\"startupAutomaticModelDownloads\":false", capability);
        Assert.Contains("\"userInitiatedCatalogDownloads\":true", capability);
        Assert.Contains("\"exactSha256Validation\":true", capability);
        Assert.Contains("\"arbitraryUrlDownloads\":false", capability);
        Assert.Contains("\"deviceWideGgufScan\":true", capability);

        var catalog = Serialize(await bridge.RunAsync("models.catalog", empty.RootElement, 0));
        Assert.Contains("\"recommendedModelId\":\"qwen35-4b-q4km\"", catalog);
        Assert.Contains("\"id\":\"qwen35-4b-q4km\"", catalog);
        Assert.Contains("\"installState\":\"not-installed\"", catalog);
        Assert.Contains("\"fit\":\"fits\"", catalog);
        Assert.Contains("\"sizeBytes\":2740937888", catalog);
    }

    [Fact]
    public async Task ModelInstallRecommendedAndCancelDelegateExactlyToManager()
    {
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
        var models = new FakeLocalModelManager();
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager(), null, models);
        using var install = JsonDocument.Parse("""{"id":"qwen35-2b-q4km"}""");
        using var empty = JsonDocument.Parse("{}");

        var installResult = Serialize(await bridge.RunAsync("models.install", install.RootElement, 0));
        Assert.Equal(1, models.InstallCount);
        Assert.Equal("qwen35-2b-q4km", models.LastInstallId);
        Assert.Contains("\"started\":true", installResult);

        var recommendedResult = Serialize(await bridge.RunAsync("models.installRecommended", empty.RootElement, 0));
        Assert.Equal(1, models.InstallRecommendedCount);
        Assert.Contains("\"modelId\":\"qwen35-4b-q4km\"", recommendedResult);

        var cancelResult = Serialize(await bridge.RunAsync("models.download.cancel", empty.RootElement, 0));
        Assert.Equal(1, models.CancelCount);
        Assert.Contains("\"message\":\"cancel requested\"", cancelResult);
    }


    [Fact]
    public async Task ModelSelectionAppliesValidManualPathAndRejectsMissingPathWithoutChangingState()
    {
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager(), null, new FakeLocalModelManager());
        var directory = Path.Combine(Path.GetTempPath(), "artas-model-selection-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var modelPath = Path.Combine(directory, "manual.gguf");
        await File.WriteAllBytesAsync(modelPath, CreateValidGguf());
        try
        {
            using var manual = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                mode = "manual",
                mainPath = modelPath,
                fastPath = string.Empty,
                fastEnabled = false,
            }, JsonSerializerOptions.Web));
            var applied = Serialize(await bridge.RunAsync("models.select", manual.RootElement, 0));
            Assert.Contains("applied\":true", applied);
            Assert.Contains("mode\":\"manual", applied);
            Assert.Contains(JsonSerializer.Serialize(modelPath, JsonSerializerOptions.Web), applied);

            using var empty = JsonDocument.Parse("{}");
            var selection = Serialize(await bridge.RunAsync("models.selection", empty.RootElement, 0));
            Assert.Contains("mode\":\"manual", selection);
            Assert.Contains("fastEnabled\":false", selection);

            using var invalid = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                mode = "manual",
                mainPath = Path.Combine(directory, "missing.gguf"),
                fastPath = string.Empty,
                fastEnabled = false,
            }, JsonSerializerOptions.Web));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("models.select", invalid.RootElement, 0));
            Assert.Contains("не существует", error.Message, StringComparison.Ordinal);
            var after = Serialize(await bridge.RunAsync("models.selection", empty.RootElement, 0));
            Assert.Contains(JsonSerializer.Serialize(modelPath, JsonSerializerOptions.Web), after);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }


    internal static byte[] CreateValidGguf()
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("GGUF"));
        writer.Write(3u);
        writer.Write(0UL);
        writer.Write(5UL);
        WriteStringValue(writer, "general.architecture", "llama");
        WriteStringValue(writer, "general.name", "Manual Test Model");
        WriteUInt64Value(writer, "general.parameter_count", 2_000_000_000UL);
        WriteUInt32Value(writer, "llama.context_length", 4096u);
        WriteUInt32Value(writer, "llama.block_count", 32u);
        writer.Flush();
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

    private static string Serialize(object? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
