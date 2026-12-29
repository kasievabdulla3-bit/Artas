using Artas.Core.Security;
using Artas.Core.Tasks;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetTaskHistoryToolAction(ITaskHistoryReader store) : IToolAction
{
    public ToolDefinition Definition { get; } = new("get_task_history", "Show recent local autonomous task runs without network access.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var limit = ParseLimit(request);
        var snapshot = store.ReadRecent(limit);
        var runs = snapshot.Runs;
        if (snapshot.ReadError)
        {
            return Task.FromResult(ToolExecutionResult.Failed("Не удалось прочитать локальную историю автономных задач; файл журнала недоступен."));
        }

        if (runs.Count == 0)
        {
            var empty = snapshot.Truncated
                ? "Файл истории превышает лимит; в его последней части не найдено читаемых автономных задач."
                : "Локальная история автономных задач пока пуста.";
            if (snapshot.InvalidLines > 0)
            {
                empty += $" Повреждённых строк журнала пропущено: {snapshot.InvalidLines}; они не считаются пустой историей.";
            }

            return Task.FromResult(ToolExecutionResult.Success(empty));
        }

        var lines = new List<string> { $"Последние автономные задачи ({runs.Count}):" };
        foreach (var run in runs)
        {
            var objective = ExternalTextSanitizer.SanitizeSingleLine(run.Objective, 100);
            var status = StatusLabel(run.Status);
            var timing = run.DurationMs == 0 ? string.Empty : $", {run.DurationMs / 1000.0:0.0} с";
            lines.Add($"• {objective} — {status}, шагов {run.StepsDone}/{run.StepsTotal}{timing}");
        }

        if (snapshot.Truncated)
        {
            lines.Add("Файл журнала превышает лимит; показаны только последние строки.");
        }

        if (snapshot.InvalidLines > 0)
        {
            lines.Add($"Повреждённых строк журнала пропущено: {snapshot.InvalidLines}.");
        }

        return Task.FromResult(ToolExecutionResult.Success($"Retrieved {runs.Count} local autonomous task run(s).", string.Join('\n', lines)));
    }

    private static int ParseLimit(ToolExecutionRequest request)
    {
        if (!request.Intent.Arguments.TryGetValue("limit", out var value))
        {
            return 5;
        }

        var parsed = value switch
        {
            int integer => integer,
            long integer when integer <= int.MaxValue => (int)integer,
            string text when int.TryParse(text, out var integer) => integer,
            _ => 5,
        };
        return Math.Clamp(parsed, 1, 10);
    }

    private static string StatusLabel(string status) => status switch
    {
        "done" => "выполнена",
        "failed" => "ошибка",
        "cancelled" => "отменена",
        "needs_user" => "ждёт пользователя",
        "running" => "выполняется",
        _ => ExternalTextSanitizer.SanitizeSingleLine(status, 40),
    };
}
