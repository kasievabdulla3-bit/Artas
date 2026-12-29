using Artas.Core.Integrations;
using Artas.Integrations.Contracts;

namespace Artas.UI.Tests;

internal sealed class FakeMcpServerManager : IMcpServerManager
{
    private readonly List<McpServerDefinition> servers = [];
    private readonly List<McpDiscoveredTool> tools = [];

    public int SaveCount { get; private set; }
    public int DeleteCount { get; private set; }
    public int EnableCount { get; private set; }
    public int TestCount { get; private set; }
    public int RefreshCount { get; private set; }
    public int CredentialStatusCount { get; private set; }
    public int CredentialSetCount { get; private set; }
    public int CredentialClearCount { get; private set; }
    public int LastCredentialLength { get; private set; }
    public McpServerDefinition? LastSaved { get; private set; }

    public void Add(McpServerDefinition server) => servers.Add(server);

    public void AddTool(McpDiscoveredTool tool) => tools.Add(tool);

    public Task<IReadOnlyList<McpServerDefinition>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<McpServerDefinition>>(servers.ToArray());

    public Task SaveAsync(McpServerDefinition server, CancellationToken cancellationToken)
    {
        SaveCount++;
        LastSaved = server;
        servers.RemoveAll(existing => existing.Id == server.Id);
        servers.Add(server);
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        DeleteCount++;
        return Task.FromResult(servers.RemoveAll(existing => existing.Id == id) > 0);
    }

    public Task<McpServerDefinition?> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken)
    {
        EnableCount++;
        var index = servers.FindIndex(existing => existing.Id == id);
        if (index < 0)
        {
            return Task.FromResult<McpServerDefinition?>(null);
        }

        servers[index] = servers[index] with { Enabled = enabled };
        return Task.FromResult<McpServerDefinition?>(servers[index]);
    }

    public Task<McpServerConnectionTestResult> TestConnectionAsync(string id, CancellationToken cancellationToken)
    {
        TestCount++;
        return Task.FromResult(new McpServerConnectionTestResult(true, 2, "test connection successful"));
    }
    public Task<IReadOnlyList<McpDiscoveredTool>> ListEnabledToolsAsync(CancellationToken cancellationToken)
    {
        var enabled = servers.Where(server => server.Enabled).Select(server => server.Id).ToHashSet(StringComparer.Ordinal);
        return Task.FromResult<IReadOnlyList<McpDiscoveredTool>>(tools.Where(tool => enabled.Contains(tool.ServerId)).ToArray());
    }

    public Task<IReadOnlyList<McpDiscoveredTool>> RefreshServerToolsAsync(string serverId, CancellationToken cancellationToken)
    {
        RefreshCount++;
        return Task.FromResult<IReadOnlyList<McpDiscoveredTool>>(tools.Where(tool => tool.ServerId == serverId).ToArray());
    }

    public Task<McpToolInvocationResult> InvokeToolAsync(string id, string toolName, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken) =>
        Task.FromResult(new McpToolInvocationResult(false, "not implemented in fake"));

    public Task<McpBearerCredentialStatus> GetBearerCredentialStatusAsync(string id, CancellationToken cancellationToken)
    {
        CredentialStatusCount++;
        return Task.FromResult(new McpBearerCredentialStatus(true, true, true, "memory", string.Empty));
    }

    public Task<McpBearerCredentialMutationResult> SetBearerCredentialAsync(string id, string credential, CancellationToken cancellationToken)
    {
        CredentialSetCount++;
        LastCredentialLength = credential.Length;
        return Task.FromResult(new McpBearerCredentialMutationResult(true, "stored"));
    }

    public Task<McpBearerCredentialMutationResult> ClearBearerCredentialAsync(string id, CancellationToken cancellationToken)
    {
        CredentialClearCount++;
        return Task.FromResult(new McpBearerCredentialMutationResult(true, "cleared"));
    }

}
