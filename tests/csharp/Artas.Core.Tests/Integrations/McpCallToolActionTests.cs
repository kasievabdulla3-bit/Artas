using Artas.Core.Integrations;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Integrations;
using Artas.Integrations.Contracts;
using Xunit;

namespace Artas.Core.Tests.Integrations;

public sealed class McpCallToolActionTests
{
    [Fact]
    public async Task ValidationAlwaysRequiresExactConfirmationForOpaquePluginEffect()
    {
        var manager = new FakeManager();
        var dispatcher = new ToolDispatcher([new McpCallToolAction(manager)]);

        var result = await dispatcher.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.NotNull(result.ApprovalFingerprint);
        Assert.Contains("MCP", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, manager.InvokeCount);
        Assert.True(result.ConfirmationFacts?.Irreversible);
        Assert.True(result.ConfirmationFacts?.PartialMutationPossible);
    }

    [Fact]
    public async Task ExactApprovalExecutesConfiguredToolAndPassesJsonArguments()
    {
        var manager = new FakeManager();
        var dispatcher = new ToolDispatcher([new McpCallToolAction(manager)]);
        var initial = await dispatcher.ExecuteAsync(Request(), CancellationToken.None);

        var approved = await dispatcher.ExecuteAsync(Request(new ToolApproval("mcp_call", initial.ApprovalFingerprint!)), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("invoked", approved.UserFacingDetail);
        Assert.Equal(1, manager.InvokeCount);
        Assert.Equal("test", manager.ServerId);
        Assert.Equal("echo", manager.ToolName);
        Assert.Equal("alpha", manager.Arguments?["first"]);
        Assert.True(manager.Arguments?["flag"] is bool boolean && boolean);
    }

    [Fact]
    public async Task ArgumentObjectKeyOrderDoesNotChangeApprovalFingerprint()
    {
        var manager = new FakeManager();
        var dispatcher = new ToolDispatcher([new McpCallToolAction(manager)]);
        var first = await dispatcher.ExecuteAsync(Request(argumentsJson: "{\"first\":\"alpha\",\"flag\":true}"), CancellationToken.None);
        var second = await dispatcher.ExecuteAsync(Request(argumentsJson: "{\"flag\":true,\"first\":\"alpha\"}"), CancellationToken.None);

        Assert.Equal(first.ApprovalFingerprint, second.ApprovalFingerprint);
    }

    [Fact]
    public async Task DisabledServerIsBlockedBeforeInvocation()
    {
        var manager = new FakeManager(enabled: false);
        var dispatcher = new ToolDispatcher([new McpCallToolAction(manager)]);

        var result = await dispatcher.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("disabled", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, manager.InvokeCount);
    }

    [Fact]
    public async Task MalformedArgumentsAreBlockedByDispatcherValidation()
    {
        var manager = new FakeManager();
        var dispatcher = new ToolDispatcher([new McpCallToolAction(manager)]);

        var result = await dispatcher.ExecuteAsync(Request(argumentsJson: "[\"not-an-object\"]"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Equal(0, manager.InvokeCount);
    }

    [Fact]
    public async Task ChangingServerConfigurationInvalidatesPriorApprovalFingerprint()
    {
        var manager = new FakeManager();
        var dispatcher = new ToolDispatcher([new McpCallToolAction(manager)]);
        var first = await dispatcher.ExecuteAsync(Request(), CancellationToken.None);
        manager.Command = "other-server.exe";
        var second = await dispatcher.ExecuteAsync(Request(), CancellationToken.None);

        Assert.NotEqual(first.ApprovalFingerprint, second.ApprovalFingerprint);
    }

    private static ToolExecutionRequest Request(ToolApproval? approval = null, string argumentsJson = "{\"first\":\"alpha\",\"flag\":true}") =>
        new(new FastIntent("mcp_call", new Dictionary<string, object?>
        {
            ["server"] = "test",
            ["tool"] = "echo",
            ["arguments"] = argumentsJson,
        }, 1), null, approval);

    private sealed class FakeManager(bool enabled = true) : IMcpServerManager
    {
        private McpServerDefinition Server => new(
            "test",
            "Test MCP",
            Command,
            ["--flag"],
            enabled,
            McpTrustLevel.ProjectScoped,
            null,
            10,
            McpTransportKind.Stdio);

        public string Command { get; set; } = "server.exe";
        public int InvokeCount { get; private set; }
        public string? ServerId { get; private set; }
        public string? ToolName { get; private set; }
        public IReadOnlyDictionary<string, object?>? Arguments { get; private set; }

        public Task<IReadOnlyList<McpServerDefinition>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpServerDefinition>>([Server]);

        public Task SaveAsync(McpServerDefinition server, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<McpServerDefinition?> SetEnabledAsync(string id, bool value, CancellationToken cancellationToken) => Task.FromResult<McpServerDefinition?>(null);
        public Task<McpServerConnectionTestResult> TestConnectionAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new McpServerConnectionTestResult(true, 1, "ok"));

        public Task<IReadOnlyList<McpDiscoveredTool>> ListEnabledToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpDiscoveredTool>>([]);

        public Task<IReadOnlyList<McpDiscoveredTool>> RefreshServerToolsAsync(string serverId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpDiscoveredTool>>([]);

        public Task<McpToolInvocationResult> InvokeToolAsync(string id, string toolName, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken)
        {
            InvokeCount++;
            ServerId = id;
            ToolName = toolName;
            Arguments = arguments;
            return Task.FromResult(new McpToolInvocationResult(true, "ok", "invoked"));
        }

        public Task<McpBearerCredentialStatus> GetBearerCredentialStatusAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new McpBearerCredentialStatus(true, false, false, "fake", string.Empty));
        public Task<McpBearerCredentialMutationResult> SetBearerCredentialAsync(string id, string credential, CancellationToken cancellationToken) =>
            Task.FromResult(new McpBearerCredentialMutationResult(true, "ok"));
        public Task<McpBearerCredentialMutationResult> ClearBearerCredentialAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new McpBearerCredentialMutationResult(true, "ok"));
    }
}
