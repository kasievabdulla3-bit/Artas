using System.Text.Json.Nodes;
using Artas.Core.Security;

namespace Artas.Integrations;

internal static class McpToolListParser
{
    public static IReadOnlyList<McpToolDefinition> Parse(JsonObject response)
    {
        if (response["result"]?["tools"] is not JsonArray tools)
        {
            return [];
        }

        var result = new List<McpToolDefinition>(Math.Min(tools.Count, 128));
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in tools)
        {
            if (result.Count >= 128 || item is not JsonObject entry)
            {
                continue;
            }

            var name = entry["name"]?.GetValue<string>()?.Trim() ?? string.Empty;
            if (name.Length is 0 or > 200 || name.Any(char.IsControl) || !names.Add(name))
            {
                continue;
            }

            var description = entry["description"]?.GetValue<string>();
            if (description is not null)
            {
                description = SecretTextRedactor.Redact(description);
                if (description.Length > 1000)
                {
                    description = description[..1000];
                }
            }

            string? schema = null;
            if (entry["inputSchema"] is JsonObject inputSchema)
            {
                schema = SecretTextRedactor.Redact(inputSchema.ToJsonString());
                if (schema.Length > 16 * 1024)
                {
                    schema = schema[..(16 * 1024)];
                }
            }

            result.Add(new McpToolDefinition(name, description, schema, entry["annotations"] is JsonObject hints && hints["readOnlyHint"]?.ToJsonString() == "true"));
        }

        return result;
    }
}
