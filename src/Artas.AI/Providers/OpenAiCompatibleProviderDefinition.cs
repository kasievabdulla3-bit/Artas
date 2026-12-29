using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artas.AI.Providers;

public sealed record OpenAiCompatibleProviderDefinition(
    string Id,
    string DisplayName,
    string Endpoint,
    string Model,
    decimal InputCostPerMillion,
    decimal OutputCostPerMillion,
    int TimeoutSeconds,
    bool Enabled,
    bool OperatorRoutingAllowed = true)
{
    public const string DeepSeekId = "deepseek";

    public void Validate()
    {
        if (!IsValidId(Id) || string.Equals(Id, DeepSeekId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Provider id must be 1-64 lowercase letters, digits, dots or hyphens and cannot be deepseek.", nameof(Id));
        }

        if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Length > 80 || DisplayName.Any(char.IsControl))
        {
            throw new ArgumentException("Provider display name must be 1-80 characters without control characters.", nameof(DisplayName));
        }

        if (!IsValidChatCompletionsEndpoint(Endpoint))
        {
            throw new ArgumentException("Provider endpoint must be an exact HTTPS /chat/completions URL without userinfo, query or fragment.", nameof(Endpoint));
        }

        if (string.IsNullOrWhiteSpace(Model) || Model.Length > 128 || Model.Any(char.IsControl) || Model.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Provider model must be 1-128 characters without whitespace or control characters.", nameof(Model));
        }

        if (InputCostPerMillion is < 0 or > 1000000 || OutputCostPerMillion is < 0 or > 1000000)
        {
            throw new ArgumentException("Provider cost rates must be between zero and one million USD per million tokens.");
        }

        if (TimeoutSeconds is < 5 or > 300)
        {
            throw new ArgumentException("Provider timeout must be between 5 and 300 seconds.", nameof(TimeoutSeconds));
        }
    }

    public JsonObject ToJson() => new()
    {
        ["id"] = Id,
        ["displayName"] = DisplayName,
        ["endpoint"] = Endpoint,
        ["model"] = Model,
        ["inputCostPerMillion"] = InputCostPerMillion,
        ["outputCostPerMillion"] = OutputCostPerMillion,
        ["timeoutSeconds"] = TimeoutSeconds,
        ["enabled"] = Enabled,
        ["operatorRoutingAllowed"] = OperatorRoutingAllowed,
    };

    public static OpenAiCompatibleProviderDefinition FromJson(JsonObject json)
    {
        var definition = new OpenAiCompatibleProviderDefinition(
            RequiredString(json, "id", 64),
            RequiredString(json, "displayName", 80),
            RequiredString(json, "endpoint", 500),
            RequiredString(json, "model", 128),
            ReadDecimal(json, "inputCostPerMillion"),
            ReadDecimal(json, "outputCostPerMillion"),
            ReadInt(json, "timeoutSeconds"),
            ReadBoolean(json, "enabled", fallback: true),
            ReadBoolean(json, "operatorRoutingAllowed", fallback: true));
        definition.Validate();
        return definition;
    }

    public static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Length <= 64
        && id.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '.' or '-')
        && (char.IsAsciiLetterLower(id[0]) || char.IsAsciiDigit(id[0]));

    public static bool IsValidChatCompletionsEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 500 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && (uri.IsDefaultPort || uri.Port is >= 1 and <= 65535)
            && uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal);
    }

    private static bool ReadBoolean(JsonObject json, string key, bool fallback)
    {
        if (json[key] is null)
        {
            return fallback;
        }

        return json[key]!.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ArgumentException("Provider configuration boolean " + key + " is invalid.", nameof(json)),
        };
    }

    private static string RequiredString(JsonObject json, string key, int maxLength)
    {
        if (json[key]?.GetValueKind() != JsonValueKind.String)
        {
            throw new ArgumentException("Provider configuration is missing required string " + key + ".", nameof(json));
        }

        var value = json[key]!.GetValue<string>();
        if (value.Length == 0 || value.Length > maxLength)
        {
            throw new ArgumentException("Provider configuration string " + key + " has invalid length.", nameof(json));
        }

        return value;
    }

    private static decimal ReadDecimal(JsonObject json, string key)
    {
        if (json[key]?.GetValueKind() != JsonValueKind.Number || !json[key]!.AsValue().TryGetValue<decimal>(out var value))
        {
            throw new ArgumentException("Provider configuration number " + key + " is invalid.", nameof(json));
        }

        return value;
    }

    private static int ReadInt(JsonObject json, string key)
    {
        if (json[key]?.GetValueKind() != JsonValueKind.Number || !json[key]!.AsValue().TryGetValue<int>(out var value))
        {
            throw new ArgumentException("Provider configuration number " + key + " is invalid.", nameof(json));
        }

        return value;
    }
}
