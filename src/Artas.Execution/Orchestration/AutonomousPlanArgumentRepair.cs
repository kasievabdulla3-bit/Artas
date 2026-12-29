using System.Text.RegularExpressions;
using Artas.Core.Routing;

namespace Artas.Execution.Orchestration;

internal static partial class AutonomousPlanArgumentRepair
{
    public static IReadOnlyList<AutonomousStep> Repair(IReadOnlyList<AutonomousStep> steps, string objective, out string diagnostic)
    {
        var notes = new List<string>();
        var repairedSteps = new List<AutonomousStep>(steps.Count);
        foreach (var step in steps)
        {
            if (step.Tool is null)
            {
                repairedSteps.Add(step);
                continue;
            }

            var arguments = new Dictionary<string, object?>(step.Arguments, StringComparer.Ordinal);
            FillMissingArgumentsFromDeterministicRoute(step, objective, steps.Count, arguments, notes);
            RepairTextFileContent(step, objective, steps.Count, arguments, notes);
            var scalarRepaired = AutonomousToolArgumentSchemaCatalog.RepairScalarArguments(step.Tool, arguments, out var scalarNotes);
            notes.AddRange(scalarNotes);
            repairedSteps.Add(step with { Arguments = scalarRepaired });
        }

        diagnostic = string.Join("; ", notes.Distinct(StringComparer.Ordinal));
        return repairedSteps;
    }

    private static void FillMissingArgumentsFromDeterministicRoute(AutonomousStep step, string objective, int planStepCount, Dictionary<string, object?> arguments, List<string> notes)
    {
        var intents = DeterministicRouter.Match(step.Instruction);
        if ((intents is null || intents.Count != 1) && planStepCount == 1)
        {
            intents = DeterministicRouter.Match(objective);
        }

        if (intents is null || intents.Count != 1 || intents[0].Tool != step.Tool)
        {
            return;
        }

        foreach (var pair in intents[0].Arguments)
        {
            if (!arguments.ContainsKey(pair.Key))
            {
                arguments[pair.Key] = pair.Value;
                notes.Add("filled missing argument '" + pair.Key + "' for tool '" + step.Tool + "' from the deterministic route");
            }
        }
    }

    private static void RepairTextFileContent(AutonomousStep step, string objective, int planStepCount, Dictionary<string, object?> arguments, List<string> notes)
    {
        if (step.Tool is not ("create_file" or "append_file"))
        {
            return;
        }

        var hasContent = arguments.TryGetValue("content", out var existingContent);
        var contentText = existingContent as string;
        var requestedContent = planStepCount == 1 ? ExtractRequestedContent(objective) : null;
        if ((!hasContent || existingContent is null || contentText?.Length == 0) && requestedContent is not null)
        {
            arguments["content"] = requestedContent;
            notes.Add("repaired argument 'content' for tool '" + step.Tool + "' from the explicit user text");
            return;
        }

        if (step.Tool == "create_file" && (!hasContent || existingContent is null))
        {
            arguments["content"] = string.Empty;
            notes.Add("filled omitted argument 'content' for tool 'create_file' with the runtime default empty text");
        }
    }

    private static string? ExtractRequestedContent(string objective)
    {
        var match = ExplicitTextContentRegex().Match(objective);
        if (!match.Success)
        {
            return null;
        }

        var content = match.Groups[1].Value.Trim().Trim('"', '«', '»');
        return content.Length == 0 || content.Length > 100_000 ? null : content;
    }

    [GeneratedRegex("""(?:\bс\s+текстом\s+|\bwith\s+(?:the\s+)?text\s+)(.+)$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 80)]
    private static partial Regex ExplicitTextContentRegex();
}
