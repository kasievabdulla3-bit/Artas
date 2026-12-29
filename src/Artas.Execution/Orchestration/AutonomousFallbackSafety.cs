using Artas.Core.Routing;
using Artas.Execution.Applications;

namespace Artas.Execution.Orchestration;

public static class AutonomousFallbackSafety
{
    public static bool CanExecuteWithoutPlanApproval(string objective, IReadOnlyList<AutonomousStep> plan)
    {
        if (plan.Count != 1 || plan[0].Tool is not { } tool || !ObjectiveShape.IsActionableObjective(objective))
        {
            return false;
        }

        var normalizedObjective = objective.ToLowerInvariant();
        return tool switch
        {
            "create_folder" => MentionsCreation(normalizedObjective)
                && MentionsFolder(normalizedObjective)
                && ArgumentSharesObjectiveToken(plan[0].Arguments.GetValueOrDefault("path"), normalizedObjective),
            "create_file" => MentionsCreation(normalizedObjective)
                && MentionsFile(normalizedObjective)
                && ArgumentSharesObjectiveToken(plan[0].Arguments.GetValueOrDefault("path"), normalizedObjective),
            "launch_app" => MentionsOpenOrLaunch(normalizedObjective)
                && ArgumentSharesObjectiveToken(plan[0].Arguments.GetValueOrDefault("name"), normalizedObjective),
            "open_file" => MentionsOpenOrLaunch(normalizedObjective)
                && MentionsFile(normalizedObjective)
                && ArgumentSharesObjectiveToken(plan[0].Arguments.GetValueOrDefault("path"), normalizedObjective),
            "open_folder" => MentionsOpenOrLaunch(normalizedObjective)
                && MentionsFolder(normalizedObjective)
                && ArgumentSharesObjectiveToken(plan[0].Arguments.GetValueOrDefault("path"), normalizedObjective),
            _ => false,
        };
    }

    private static bool MentionsCreation(string objective) =>
        objective.Contains("создай", StringComparison.Ordinal)
        || objective.Contains("создать", StringComparison.Ordinal)
        || objective.Contains("создаю", StringComparison.Ordinal)
        || objective.Contains("сознаю", StringComparison.Ordinal)
        || objective.Contains("сделай", StringComparison.Ordinal)
        || objective.Contains("сделать", StringComparison.Ordinal)
        || objective.Contains("create", StringComparison.Ordinal)
        || objective.Contains("make", StringComparison.Ordinal);

    private static bool MentionsOpenOrLaunch(string objective) =>
        objective.Contains("открой", StringComparison.Ordinal)
        || objective.Contains("открыть", StringComparison.Ordinal)
        || objective.Contains("запусти", StringComparison.Ordinal)
        || objective.Contains("запустить", StringComparison.Ordinal)
        || objective.Contains("open", StringComparison.Ordinal)
        || objective.Contains("launch", StringComparison.Ordinal)
        || objective.Contains("run", StringComparison.Ordinal);

    private static bool MentionsFolder(string objective) =>
        objective.Contains("папк", StringComparison.Ordinal)
        || objective.Contains("каталог", StringComparison.Ordinal)
        || objective.Contains("folder", StringComparison.Ordinal)
        || objective.Contains("directory", StringComparison.Ordinal);

    private static bool MentionsFile(string objective) =>
        objective.Contains("файл", StringComparison.Ordinal)
        || objective.Contains("file", StringComparison.Ordinal)
        || objective.Contains('.') && objective.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(token => token.Contains('.') && token.Length > 1);

    private static bool ArgumentSharesObjectiveToken(object? value, string objective)
    {
        if (value is not string raw || raw.Trim().Length == 0)
        {
            return false;
        }

        var trimmedPath = raw.Trim();
        var pathSegments = trimmedPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(trimmedPath) || pathSegments.Any(segment => segment is ".." or "."))
        {
            return false;
        }

        var leaf = trimmedPath.Trim('"', '«', '»').Replace('/', '\\').TrimEnd('\\');
        var separator = leaf.LastIndexOf('\\');
        if (separator >= 0)
        {
            leaf = leaf[(separator + 1)..];
        }

        var tokens = leaf
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(part => part.Split(['.', ',', ';', ':', '-', '_', '(', ')', '[', ']', '{', '}'], StringSplitOptions.RemoveEmptyEntries))
            .Where(token => token.Length >= 3)
            .ToArray();
        return tokens.Any(token => TokenMentioned(token, objective));
    }

    private static bool TokenMentioned(string token, string objective)
    {
        if (objective.Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (token.Length >= 4)
        {
            var inflectionStem = token[..^1];
            if (inflectionStem.Length >= 3 && objective.Contains(inflectionStem, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var transliteratedObjective = ApplicationCatalog.TransliterateRussian(objective);
        if (transliteratedObjective.Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (token.Length >= 4)
        {
            var inflectionStem = token[..^1];
            if (inflectionStem.Length >= 3 && transliteratedObjective.Contains(inflectionStem, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var transliteratedToken = ApplicationCatalog.TransliterateRussian(token.ToLowerInvariant());
        return transliteratedToken.Length >= 3
            && (objective.Contains(transliteratedToken, StringComparison.OrdinalIgnoreCase)
                || transliteratedObjective.Contains(transliteratedToken, StringComparison.OrdinalIgnoreCase));
    }
}
