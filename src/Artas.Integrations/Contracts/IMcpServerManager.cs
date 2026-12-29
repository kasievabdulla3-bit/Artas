using Artas.Core.Integrations;
namespace Artas.Integrations.Contracts;

public interface IMcpServerManager : IMcpToolCatalog
{
    Task<IReadOnlyList<McpServerDefinition>> ListAsync(CancellationToken cancellationToken);

    Task SaveAsync(McpServerDefinition server, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken);

    Task<McpServerDefinition?> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken);

    Task<McpServerConnectionTestResult> TestConnectionAsync(string id, CancellationToken cancellationToken);

    Task<McpToolInvocationResult> InvokeToolAsync(string id, string toolName, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken);

    Task<McpBearerCredentialStatus> GetBearerCredentialStatusAsync(string id, CancellationToken cancellationToken);

    Task<McpBearerCredentialMutationResult> SetBearerCredentialAsync(string id, string credential, CancellationToken cancellationToken);

    Task<McpBearerCredentialMutationResult> ClearBearerCredentialAsync(string id, CancellationToken cancellationToken);
}
