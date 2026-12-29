using System.Text.Json;

namespace Artas.Execution.Orchestration;

public static class AutonomousPlanParser
{
    public const int MaxSteps = 8;

    private const string ResponseSchemaTemplate = """
    {
      "type": "object",
      "additionalProperties": false,
      "required": ["steps"],
      "properties": {
        "steps": {
          "type": "array",
          "minItems": 0,
          "maxItems": 8,
          "items": {
            "anyOf": [
              { "type": "string", "minLength": 1, "maxLength": 300 },
              {
                "type": "object",
                "additionalProperties": false,
                "required": ["instruction", "tool", "args"],
                "properties": {
                  "instruction": { "type": "string", "minLength": 1, "maxLength": 300 },
                  "tool": { "type": "string", "maxLength": 80, "enum": [__PLANNER_TOOL_ENUM__] },
                  "args": {
                    "type": "object",
                    "maxProperties": 20,
                    "additionalProperties": { "type": ["string", "number", "boolean", "null"] }
                  },
                  "depends_on": {
                    "type": "array",
                    "maxItems": 16,
                    "items": { "type": "integer" }
                  },
                  "verify": {
                    "type": "object",
                    "additionalProperties": false,
                    "required": ["type"],
                    "properties": {
                      "type": { "type": "string", "maxLength": 80, "enum": [__VERIFICATION_TYPE_ENUM__] },
                      "path": { "type": "string", "maxLength": 1000 },
                      "text": { "type": "string", "maxLength": 1000 },
                      "value": { "type": ["string", "number", "integer", "boolean", "null"] },
                      "window_title": { "type": "string", "maxLength": 200 },
                      "element_name": { "type": "string", "maxLength": 200 },
                      "control_type": { "type": "string", "maxLength": 80 }
                    }
                  }
                }
              }
            ]
          }
        }
      }
    }
    """;

    public static readonly string ResponseSchemaJson = BuildResponseSchemaJson(AutonomousPlannerToolNames.All);

    public static string BuildResponseSchemaJson(IEnumerable<string> plannerToolNames) => ResponseSchemaTemplate
        .Replace(
            "__PLANNER_TOOL_ENUM__",
            string.Join(',', plannerToolNames.Distinct(StringComparer.Ordinal).Select(name => "\"" + name + "\"")),
            StringComparison.Ordinal)
        .Replace(
            "__VERIFICATION_TYPE_ENUM__",
            string.Join(',', AutonomousStepVerification.SupportedTypeNames.Select(name => "\"" + name + "\"")),
            StringComparison.Ordinal);

    public static IReadOnlyList<AutonomousStep>? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var candidate = text.Trim();
        if (candidate.Contains("```", StringComparison.Ordinal))
        {
            var startFence = candidate.IndexOf("```", StringComparison.Ordinal);
            var jsonStart = candidate.IndexOf('\n', startFence);
            var endFence = candidate.LastIndexOf("```", StringComparison.Ordinal);
            if (jsonStart > startFence && endFence > jsonStart)
            {
                candidate = candidate[(jsonStart + 1)..endFence].Trim();
            }
        }

        try
        {
            using var document = JsonDocument.Parse(candidate, new JsonDocumentOptions { MaxDepth = 16 });
            JsonElement stepsElement;
            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                stepsElement = document.RootElement;
            }
            else if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                var properties = document.RootElement.EnumerateObject().Take(3).ToArray();
                if (properties.Length != 1 || properties[0].Name != "steps" || properties[0].Value.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                stepsElement = properties[0].Value;
            }
            else
            {
                return null;
            }

            var elements = stepsElement.EnumerateArray().ToArray();
            if (elements.Length > MaxSteps)
            {
                return null;
            }

            var steps = new List<AutonomousStep>(elements.Length);
            foreach (var element in elements)
            {
                var step = AutonomousStep.FromJson(element);
                if (step is null)
                {
                    return null;
                }

                steps.Add(step);
            }

            return steps;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
