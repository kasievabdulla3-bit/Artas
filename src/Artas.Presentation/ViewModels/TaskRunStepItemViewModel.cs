using Artas.Core.Security;
using Artas.Core.Tasks;

namespace Artas.Presentation.ViewModels;

public sealed class TaskRunStepItemViewModel
{
    public TaskRunStepItemViewModel(TaskRunStepSummary step)
    {
        TitleText = step.Number + ". " + (step.Instruction.Length == 0 ? "шаг без сохранённой инструкции" : step.Instruction);
        StatusText = StatusLabel(step.Status);
        var duration = step.DurationMs is > 0 ? " · " + (step.DurationMs.Value / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " с" : string.Empty;
        var tool = string.IsNullOrWhiteSpace(step.Tool) ? string.Empty : step.Tool + " · ";
        var dependency = step.DependsOn is null
            ? string.Empty
            : step.DependsOn.Count == 0 ? " · независимый" : " · после " + string.Join(", ", step.DependsOn);
        DetailText = tool + StatusText + duration + dependency;
        VerificationText = step.VerificationDetail is null ? string.Empty : "проверка: " + step.VerificationDetail;
        ShowVerification = step.VerificationDetail is { Length: > 0 };
    }

    public string TitleText { get; }

    public string StatusText { get; }

    public string DetailText { get; }

    public string VerificationText { get; }

    public bool ShowVerification { get; }

    private static string StatusLabel(string? status) => status switch
    {
        null or "" => "нет данных",
        "success" => "выполнен",
        "failed" => "ошибка",
        "blocked" => "заблокирован",
        "cancelled" => "отменён",
        "skipped" => "пропущен",
        "requires_confirmation" => "ждёт подтверждения",
        "verification_failed" => "проверка не подтверждена",
        _ => ExternalTextSanitizer.SanitizeSingleLine(status, 50),
    };
}
