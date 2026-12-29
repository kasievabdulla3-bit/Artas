using Artas.Core.Security;
using Artas.Core.Tasks;

namespace Artas.Presentation.ViewModels;

public sealed class TaskRunItemViewModel
{
    public TaskRunItemViewModel(TaskRunSummary run)
    {
        Objective = run.Objective;
        StatusText = StatusLabel(run.Status);
        IsDone = run.Status == "done";
        IsFailed = run.Status == "failed";
        IsInterrupted = run.Status is "cancelled" or "paused" or "needs_user";
        IsRunning = run.Status == "running";
        HasUnknownStatus = run.Status is not ("done" or "failed" or "cancelled" or "paused" or "needs_user" or "running");
        var parts = new List<string>();
        if (run.StartedAt is not null)
        {
            parts.Add(run.StartedAt.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        }

        parts.Add("шагов " + run.StepsDone + "/" + run.StepsTotal);
        if (run.DurationMs > 0)
        {
            parts.Add((run.DurationMs / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " с");
        }

        if (run.PlannerFallback)
        {
            parts.Add("аварийный планировщик");
        }

        MetaText = string.Join(" · ", parts);
        Steps = run.Steps.Select(step => new TaskRunStepItemViewModel(step)).ToArray();
        ShowSteps = Steps.Count != 0;
    }

    public string Objective { get; }

    public string StatusText { get; }

    public bool IsDone { get; }

    public bool IsFailed { get; }

    public bool IsInterrupted { get; }

    public bool IsRunning { get; }

    public bool HasUnknownStatus { get; }

    public string MetaText { get; }

    public IReadOnlyList<TaskRunStepItemViewModel> Steps { get; }

    public bool ShowSteps { get; }

    private static string StatusLabel(string status) => status switch
    {
        "done" => "выполнена",
        "failed" => "ошибка",
        "cancelled" => "отменена",
        "paused" => "приостановлена",
        "needs_user" => "ждёт пользователя",
        "running" => "выполняется",
        _ => ExternalTextSanitizer.SanitizeSingleLine(status, 50),
    };
}
