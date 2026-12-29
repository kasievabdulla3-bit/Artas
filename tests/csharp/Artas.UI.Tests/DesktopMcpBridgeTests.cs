using System.Text.Json;
using Artas.Engine;
using Artas.Core.Integrations;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using Artas.Integrations.Contracts;
using Artas.Presentation.ViewModels;
using Xunit;

namespace Artas.UI.Tests;

public sealed class DesktopMcpBridgeTests
{
    [Fact]
    public async Task DiscoveredToolsAreExposedAsReadOnlyMetadataAndRefreshIsAvailable()
    {
        var manager = new FakeMcpServerManager();
        manager.Add(new McpServerDefinition("test", "Test MCP", "server.exe", [], true, McpTrustLevel.Untrusted, null, 30));
        manager.AddTool(new McpDiscoveredTool(
            "test",
            "Test MCP",
            "echo",
            "echo text",
            """{"type":"object","properties":{"query":{"type":"string"}}}""",
            DateTimeOffset.UtcNow));
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), new FakeProjectChatService(), manager);
        using var empty = JsonDocument.Parse("{}");
        using var refresh = JsonDocument.Parse("""{"id":"test"}""");

        var tools = Assert.IsAssignableFrom<IReadOnlyList<McpDiscoveredTool>>(await bridge.RunAsync("mcp.tools", empty.RootElement, 1));
        var tool = Assert.Single(tools);
        Assert.Equal("echo", tool.Name);
        Assert.Contains("query", tool.InputSchemaJson, StringComparison.Ordinal);
        Assert.Null(Record.Exception(() => JsonSerializer.Serialize(tools, JsonSerializerOptions.Web)));

        var refreshed = Assert.IsAssignableFrom<IReadOnlyList<McpDiscoveredTool>>(await bridge.RunAsync("mcp.tools.refresh", refresh.RootElement, 2));
        Assert.Single(refreshed);
        Assert.Equal(1, manager.RefreshCount);
    }

    [Fact]
    public async Task CapabilityAdvertisesPersistentInvocationDiscoveryAndExactApproval()
    {
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager());
        using var empty = JsonDocument.Parse("{}");

        var capability = await bridge.RunAsync("mcp.capability", empty.RootElement, 1);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(capability, JsonSerializerOptions.Web));

        Assert.True(json.RootElement.GetProperty("available").GetBoolean());
        Assert.True(json.RootElement.GetProperty("persistentRuntime").GetBoolean());
        Assert.True(json.RootElement.GetProperty("discoveryCache").GetBoolean());
        Assert.True(json.RootElement.GetProperty("plannerExposure").GetBoolean());
        Assert.True(json.RootElement.GetProperty("toolInvocation").GetBoolean());
        Assert.True(json.RootElement.GetProperty("exactApprovalForToolCalls").GetBoolean());
        Assert.True(json.RootElement.GetProperty("boundedArgumentsAndOutput").GetBoolean());
    }
}
