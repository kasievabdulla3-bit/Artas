namespace Artas.Execution.Orchestration;

public static class AutonomousDependencyNormalizer
{
    private static readonly HashSet<string> ParallelReadOnlyScanTools = new(StringComparer.Ordinal)
    {
        "compare_files", "compare_folders", "find_large_files", "search_text_in_files",
    };

    public static IReadOnlyList<int> EffectiveDependencies(IReadOnlyList<AutonomousStep> plan, int index)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (index <= 0)
        {
            return [];
        }

        var conservative = new[] { index };
        var stepNumber = index + 1;
        var raw = plan[index].DependsOn;
        if (raw is null)
        {
            if (!ParallelReadOnlyScanTools.Contains(plan[index].Tool ?? string.Empty))
            {
                return conservative;
            }

            for (var previous = index - 1; previous >= 0; previous--)
            {
                if (!ParallelReadOnlyScanTools.Contains(plan[previous].Tool ?? string.Empty))
                {
                    return [previous + 1];
                }
            }

            return [];
        }

        var distinct = raw.Distinct().ToArray();
        if (distinct.Length > AutonomousPlanParser.MaxSteps * 2
            || distinct.Any(dependency => dependency < 1 || dependency > plan.Count || dependency >= stepNumber))
        {
            return conservative;
        }

        return distinct.OrderBy(dependency => dependency).ToArray();
    }
}
