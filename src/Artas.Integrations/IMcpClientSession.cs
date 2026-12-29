using System.Text.Json.Nodes;

namespace Artas.Integrations;

internal interface IMcpClientSession : IDisposable
{
    bool IsAlive { get; }

    Task<IReadOnlyList<McpToolDefinition>> ListToolsAsync(CancellationToken cancellationToken);

    Task<JsonObject> ReadCatalogAsync(string method, JsonObject parameters, CancellationToken token);

    Task<JsonObject> CallToolAsync(string toolName, JsonObject arguments, CancellationToken cancellationToken);
}
