namespace Artas.Core.Integrations;

public sealed record McpDiscoveredTool(
    string ServerId,
    string ServerDisplayName,
    string Name,
    string? Description,
    string? InputSchemaJson,
    DateTimeOffset DiscoveredAt);

public interface IMcpToolCatalog
{
    Task<IReadOnlyList<McpDiscoveredTool>> ListEnabledToolsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<McpDiscoveredTool>> RefreshServerToolsAsync(string serverId, CancellationToken cancellationToken);
}
