namespace Artas.Core.Tasks;

public sealed record TaskRunSummary(
    string Id,
    string Objective,
    string Status,
    int StepsDone,
    int StepsTotal,
    long DurationMs,
    bool PlannerFallback,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<TaskRunStepSummary> Steps);
