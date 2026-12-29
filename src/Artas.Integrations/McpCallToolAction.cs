using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Errors;
using Artas.Core.Tools;
using Artas.Integrations.Contracts;

namespace Artas.Integrations;

public sealed class McpCallToolAction(IMcpServerManager servers) : IToolAction
{
    public ToolDefinition Definition { get; } = new(
        "mcp_call",
        "Invoke a configured MCP server tool after exact user approval.",
        ToolRiskLevel.ExternalEffect,
        UsesNetwork: true,
        TouchesFiles: false,
        CanInjectInput: false);

    public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var serverId = RequiredString(request, "server");
        var toolName = RequiredString(request, "tool");
        var arguments = ParseArguments(OptionalString(request, "arguments"));
        var server = (await servers.ListAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(item => string.Equals(item.Id, serverId, StringComparison.Ordinal));
        if (server is null)
        {
            return ToolValidationResult.Blocked("MCP server is not configured.", "mcp:" + serverId);
        }

        if (!server.Enabled)
        {
            return ToolValidationResult.Blocked("MCP server is disabled.", ExactTarget(server, toolName));
        }

        var exactTarget = ExactTarget(server, toolName);
        var fingerprint = Fingerprint(server, toolName, arguments.Canonical);
        return ToolValidationResult.RequiresConfirmation(
            "MCP tools are external plugin operations. Their effects cannot be fully verified by Artas before execution; approve only this exact server, tool and argument payload.",
            exactTarget,
            fingerprint,
            new ToolConfirmationFacts(
                Target: exactTarget,
                Irreversible: true,
                PartialMutationPossible: true,
                ConsequenceSummary: "The configured MCP server may read data, mutate local state or cause external effects depending on the plugin implementation.",
                CancellationMeaning: "Cancellation stops waiting for the local MCP connection, but server-side effects that already started cannot be rolled back.",
                InputInjection: false));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var serverId = RequiredString(request, "server");
        var toolName = RequiredString(request, "tool");
        var arguments = ParseArguments(OptionalString(request, "arguments"));
        var result = await servers.InvokeToolAsync(serverId, toolName, arguments.Values, cancellationToken).ConfigureAwait(false);
        return result.Success
            ? ToolExecutionResult.Success(result.Message, result.Text)
            : ToolExecutionResult.Failed(result.Message, result.Text);
    }

    private static string ExactTarget(McpServerDefinition server, string toolName) => "mcp:" + server.Id + ":" + toolName;

    private static string Fingerprint(McpServerDefinition server, string toolName, string canonicalArguments)
    {
        var configuration = string.Join('|',
            server.Transport,
            server.Command ?? string.Empty,
            server.Url ?? string.Empty,
            string.Join('\u001f', server.Arguments),
            server.WorkingDirectory ?? string.Empty,
            server.TimeoutSeconds,
            server.TrustLevel,
            server.UseBearerCredential);
        var payload = configuration + "|" + server.Id + "|" + toolName + "|" + canonicalArguments;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static (IReadOnlyDictionary<string, object?> Values, string Canonical) ParseArguments(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return (new Dictionary<string, object?>(), "{}");
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject
                ?? throw new ArtasException(ArtasErrorCode.InvalidInput, "MCP tool arguments must be a JSON object.");
        }
        catch (JsonException error)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "MCP tool arguments must be valid JSON: " + error.Message);
        }

        if (root.Count > 64)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "MCP tool arguments are limited to 64 top-level properties.");
        }

        return (root.ToDictionary(pair => pair.Key, pair => UnwrapJsonValue(pair.Value), StringComparer.Ordinal), Canonicalize(root));
    }

    private static object? UnwrapJsonValue(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return node;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        if (value.TryGetValue<bool>(out var boolean))
        {
            return boolean;
        }

        if (value.TryGetValue<int>(out var integer))
        {
            return integer;
        }

        if (value.TryGetValue<long>(out var longValue))
        {
            return longValue;
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            return doubleValue;
        }

        return node;
    }

    private static string Canonicalize(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "null";
            case JsonObject objectValue:
                return "{" + string.Join(',', objectValue
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => JsonSerializer.Serialize(pair.Key) + ':' + Canonicalize(pair.Value))) + "}";
            case JsonArray array:
                return "[" + string.Join(',', array.Select(Canonicalize)) + "]";
            default:
                return node.ToJsonString();
        }
    }

    private static string RequiredString(ToolExecutionRequest request, string name)
    {
        if (!request.Intent.Arguments.TryGetValue(name, out var value) || value is not string text || string.IsNullOrWhiteSpace(text))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "MCP tool invocation is missing required argument '" + name + "'.");
        }

        if (text.Length > 200 || text.Any(char.IsControl))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "MCP tool invocation argument '" + name + "' must be 1–200 visible characters.");
        }

        return text;
    }

    private static string OptionalString(ToolExecutionRequest request, string name) =>
        request.Intent.Arguments.TryGetValue(name, out var value) && value is string text ? text : string.Empty;
}
