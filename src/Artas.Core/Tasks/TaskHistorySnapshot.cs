namespace Artas.Core.Tasks;

public sealed record TaskHistorySnapshot(IReadOnlyList<TaskRunSummary> Runs, int InvalidLines, bool ReadError, bool Truncated = false);
