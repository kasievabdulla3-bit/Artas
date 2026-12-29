using System.Text.Json.Nodes;

namespace Artas.Integrations;

internal static class McpJsonRpc
{
    public static JsonObject InitializeRequest(int id) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["method"] = "initialize",
        ["params"] = new JsonObject
        {
            ["protocolVersion"] = "2025-03-26",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "Artas", ["version"] = "1.0" },
        },
    };

    public static JsonObject InitializedNotification() => new()
    {
        ["jsonrpc"] = "2.0",
        ["method"] = "notifications/initialized",
    };

    public static JsonObject Request(int id, string method, JsonObject parameters) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["method"] = method,
        ["params"] = parameters,
    };

    public static bool HasResponseId(JsonObject message, int id) =>
        message["id"] is JsonValue value && value.TryGetValue<int>(out var responseId) && responseId == id;
}
