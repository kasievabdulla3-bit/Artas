using System.Text.Json;
using System.Text.Json.Nodes;

namespace Artas.AI;

public static class AssistantContent
{
    // Providers may return a string or an ordered list of explicitly typed text parts.
    // Never use reasoning_content, reasoning parts, or unfinished thinking as an answer.
    public static string? Read(JsonNode? message)
    {
        if (message is not JsonObject obj) return null;
        var text = obj["content"] switch
        {
            JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
            JsonArray parts => string.Concat(parts.OfType<JsonObject>()
                .Where(part => part["type"]?.ToString() is "text" or "output_text"
                    && part["text"]?.GetValueKind() == JsonValueKind.String)
                .Select(part => part["text"]!.GetValue<string>())),
            _ => ""
        };
        var answer = text.AsSpan().Trim();
        while (answer.StartsWith("<think>",StringComparison.OrdinalIgnoreCase))
        {
            var end = answer.IndexOf("</think>",StringComparison.OrdinalIgnoreCase);
            if (end < 0) return null;
            answer = answer[(end + "</think>".Length)..].TrimStart();
        }
        return answer.IsEmpty ? null : answer.ToString();
    }
}
