using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Integrations.Contracts;

namespace Artas.Integrations;

internal sealed class McpStreamableHttpSession : IMcpClientSession
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly string? _sessionId;
    private int _nextId = 2;
    private bool _disposed;

    public bool IsAlive => !_disposed;

    private McpStreamableHttpSession(HttpClient http, string url, string? sessionId)
    {
        _http = http;
        _url = url;
        _sessionId = sessionId;
    }

    public static async Task<McpStreamableHttpSession> ConnectAsync(McpServerDefinition server, string? bearer, CancellationToken cancellationToken)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        if (!string.IsNullOrWhiteSpace(bearer))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        var initial = new McpStreamableHttpSession(http, server.Url!, null);
        try
        {
            string? sessionId;
            using (var initializeResponse = await initial.PostAsync(McpJsonRpc.InitializeRequest(1), includeSessionId: false, cancellationToken).ConfigureAwait(false))
            {
                sessionId = initializeResponse.Headers.TryGetValues("mcp-session-id", out var values) ? values.FirstOrDefault() : null;
                var initialize = await ReadJsonRpcAsync(initializeResponse, 1, cancellationToken).ConfigureAwait(false);
                if (initialize?["result"] is null)
                {
                    throw new InvalidOperationException("MCP HTTP endpoint rejected or did not answer initialize.");
                }
            }

            var session = new McpStreamableHttpSession(http, server.Url!, sessionId);
            await session.NotifyInitializedAsync(cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    public async Task<IReadOnlyList<McpToolDefinition>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var response = await RequestAsync("tools/list", new JsonObject(), cancellationToken).ConfigureAwait(false);
        return McpToolListParser.Parse(response);
    }

    public Task<JsonObject> ReadCatalogAsync(string method, JsonObject parameters, CancellationToken token) =>
        method is "prompts/list" or "resources/list" or "prompts/get" or "resources/read"
            ? RequestAsync(method, parameters, token)
            : throw new InvalidOperationException("Unsupported MCP operation.");

    public Task<JsonObject> CallToolAsync(string toolName, JsonObject arguments, CancellationToken cancellationToken) =>
        RequestAsync("tools/call", new JsonObject
        {
            ["name"] = toolName,
            ["arguments"] = arguments,
        }, cancellationToken);

    private async Task NotifyInitializedAsync(CancellationToken cancellationToken)
    {
        using var response = await PostAsync(McpJsonRpc.InitializedNotification(), includeSessionId: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonObject> RequestAsync(string method, JsonObject parameters, CancellationToken cancellationToken)
    {
        var id = _nextId++;
        using var response = await PostAsync(McpJsonRpc.Request(id, method, parameters), includeSessionId: true, cancellationToken).ConfigureAwait(false);
        return await ReadJsonRpcAsync(response, id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("MCP HTTP endpoint did not return a response to " + method + ".");
    }

    private async Task<HttpResponseMessage> PostAsync(JsonObject payload, bool includeSessionId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (includeSessionId && _sessionId is not null)
        {
            request.Headers.TryAddWithoutValidation("mcp-session-id", _sessionId);
        }

        var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode is < 200 or >= 300)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException("MCP HTTP endpoint returned status " + status + ".");
        }

        return response;
    }

    private static async Task<JsonObject?> ReadJsonRpcAsync(HttpResponseMessage response, int id, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (text.Length > 1024 * 1024)
        {
            throw new InvalidOperationException("MCP HTTP endpoint returned an oversized response.");
        }

        if ((response.Content.Headers.ContentType?.MediaType ?? string.Empty).Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    if (JsonNode.Parse(line[5..].Trim()) is JsonObject message && McpJsonRpc.HasResponseId(message, id))
                    {
                        return message;
                    }
                }
                catch (JsonException)
                {
                }
            }

            return null;
        }

        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _http.Dispose();
    }
}
