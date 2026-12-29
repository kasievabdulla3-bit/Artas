using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Security;

namespace Artas.Execution.Orchestration;

public sealed record AutonomousStep(string Instruction, string? Tool, IReadOnlyDictionary<string, object?> Arguments, AutonomousStepVerification? Verification = null, IReadOnlyList<int>? DependsOn = null)
{
    public static AutonomousStep? FromJson(JsonElement element, int maxInstructionChars = 300, int maxArgumentJsonChars = 20000)
    {
        string? instruction = null;
        string? tool = null;
        AutonomousStepVerification? verification = null;
        IReadOnlyList<int>? dependsOn = null;
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        var objectForm = element.ValueKind == JsonValueKind.Object;
        if (element.ValueKind == JsonValueKind.String)
        {
            instruction = element.GetString();
        }
        else if (objectForm)
        {
            var properties = element.EnumerateObject().Take(6).ToArray();
            if (properties.Length > 5
                || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length
                || properties.Any(property => property.Name is not ("instruction" or "tool" or "args" or "depends_on" or "verify")))
            {
                return null;
            }

            if (!element.TryGetProperty("instruction", out var instructionNode) || instructionNode.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            instruction = instructionNode.GetString();
            if (!element.TryGetProperty("tool", out var toolNode) || toolNode.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            tool = toolNode.GetString();
            if (!element.TryGetProperty("args", out var argsNode) || argsNode.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var serialized = argsNode.GetRawText();
            if (serialized.Length > maxArgumentJsonChars)
            {
                return null;
            }

            var argumentProperties = argsNode.EnumerateObject().Take(21).ToArray();
            if (argumentProperties.Length > 20 || argumentProperties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != argumentProperties.Length)
            {
                return null;
            }

            foreach (var property in argumentProperties)
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    return null;
                }

                arguments[property.Name] = JsonValue(property.Value);
            }

            if (element.TryGetProperty("depends_on", out var dependsNode))
            {
                dependsOn = ParseDependsOn(dependsNode);
                if (dependsOn is null)
                {
                    return null;
                }
            }

            if (element.TryGetProperty("verify", out var verifyNode))
            {
                verification = ParseVerification(verifyNode);
                if (verification is null)
                {
                    return null;
                }
            }
        }

        instruction = CleanInstruction(instruction, maxInstructionChars);
        if (instruction is null)
        {
            return null;
        }

        if (tool is not null)
        {
            tool = tool.Trim();
            if (tool.Length == 0 || tool.Length > 80 || tool.Any(char.IsControl))
            {
                tool = null;
            }
        }

        return objectForm && tool is null
            ? null
            : new AutonomousStep(instruction, tool, arguments, verification, dependsOn);
    }

    private static List<int>? ParseDependsOn(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = element.EnumerateArray().Take(AutonomousPlanParser.MaxSteps * 2 + 1).ToArray();
        if (values.Length > AutonomousPlanParser.MaxSteps * 2)
        {
            return null;
        }

        var dependencies = new List<int>(values.Length);
        foreach (var value in values)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var dependency))
            {
                return null;
            }

            dependencies.Add(dependency);
        }

        return dependencies;
    }

    private static AutonomousStepVerification? ParseVerification(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object || element.GetRawText().Length > 2000)
        {
            return null;
        }

        var properties = element.EnumerateObject().Take(8).ToArray();
        if (properties.Length > 7 || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length)
        {
            return null;
        }

        string? type = null;
        var criteria = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (property.Name == "type")
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                type = property.Value.GetString()?.Trim();
                continue;
            }

            if (!AutonomousStepVerification.IsAllowedCriteriaKey(property.Name) || property.Name.Length > 80 || property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return null;
            }

            criteria[property.Name] = JsonValue(property.Value);
        }

        return !string.IsNullOrWhiteSpace(type)
            && type.Length <= 80
            && !type.Any(char.IsControl)
            && AutonomousStepVerification.IsSupportedType(type)
            && AutonomousStepVerification.HasValidCriteriaShape(type, criteria)
            ? new AutonomousStepVerification(type, criteria)
            : null;
    }

    private static string? CleanInstruction(string? value, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var clean = string.Join(' ', ExternalTextSanitizer.SanitizeSingleLine(value, maxChars + 100).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return clean.Length == 0 || clean.Length > maxChars ? null : clean;
    }

    private static object? JsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number when value.TryGetInt32(out var integer) => integer,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => value.GetRawText(),
    };
}
