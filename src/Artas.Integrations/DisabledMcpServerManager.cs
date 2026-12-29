using Artas.Core.Integrations;
using Artas.Integrations.Contracts;

namespace Artas.Integrations;

public sealed class DisabledMcpServerManager : IMcpServerManager
{
    private const string DisabledMessage = "MCP plugins are not included in the Windows-first core build.";

    public Task<IReadOnlyList<McpServerDefinition>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<McpServerDefinition>>([]);

    public Task SaveAsync(McpServerDefinition server, CancellationToken cancellationToken) =>
        throw new InvalidOperationException(DisabledMessage);

    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<McpServerDefinition?> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken) =>
        Task.FromResult<McpServerDefinition?>(null);

    public Task<IReadOnlyList<McpDiscoveredTool>> ListEnabledToolsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<McpDiscoveredTool>>([]);

    public Task<IReadOnlyList<McpDiscoveredTool>> RefreshServerToolsAsync(string serverId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<McpDiscoveredTool>>([]);

    public Task<McpToolInvocationResult> InvokeToolAsync(string id, string toolName, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken) =>
        Task.FromResult(new McpToolInvocationResult(false, DisabledMessage));

    public Task<McpServerConnectionTestResult> TestConnectionAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult(new McpServerConnectionTestResult(false, 0, DisabledMessage));

    public Task<McpBearerCredentialStatus> GetBearerCredentialStatusAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult(new McpBearerCredentialStatus(false, false, false, "disabled", DisabledMessage));

    public Task<McpBearerCredentialMutationResult> SetBearerCredentialAsync(string id, string credential, CancellationToken cancellationToken) =>
        Task.FromResult(new McpBearerCredentialMutationResult(false, DisabledMessage));

    public Task<McpBearerCredentialMutationResult> ClearBearerCredentialAsync(string id, CancellationToken cancellationToken) =>
        Task.FromResult(new McpBearerCredentialMutationResult(false, DisabledMessage));
}
