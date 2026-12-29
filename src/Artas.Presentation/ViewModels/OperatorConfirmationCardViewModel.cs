namespace Artas.Presentation.ViewModels;

public sealed class OperatorConfirmationCardViewModel
{
    public OperatorConfirmationCardViewModel(OperatorConfirmationSnapshot confirmation)
    {
        ActionText = ActionLabel(confirmation.ActionKind);
        OriginText = OriginLabel(confirmation.Origin);
        HeaderMetaText = ActionText + " · " + OriginText;
        RiskText = confirmation.Risk switch
        {
            OperatorConfirmationRisk.Destructive => "разрушительное",
            OperatorConfirmationRisk.ExternalEffect => "внешнее действие",
            OperatorConfirmationRisk.LocalMutation => "локальное изменение",
            OperatorConfirmationRisk.ReadOnly => "только чтение",
            _ => "риск неизвестен",
        };
        IsErrorRisk = confirmation.Risk == OperatorConfirmationRisk.Destructive;
        IsWarningRisk = confirmation.Risk is OperatorConfirmationRisk.ExternalEffect or OperatorConfirmationRisk.LocalMutation or OperatorConfirmationRisk.Unknown;
        IsSuccessRisk = confirmation.Risk == OperatorConfirmationRisk.ReadOnly;
        IsInfoRisk = !IsErrorRisk && !IsWarningRisk && !IsSuccessRisk;
        TargetText = confirmation.TargetSummary ?? "точный объект смотрите в тексте ниже";
        ScopeText = BuildScopeText(confirmation);
        HasScopeText = !string.IsNullOrWhiteSpace(ScopeText);
        SafetyFactsText = BuildSafetyFactsText(confirmation);
        HasSafetyFactsText = !string.IsNullOrWhiteSpace(SafetyFactsText);
        DetailsIncomplete = confirmation.DetailsIncomplete;
        DetailsIncompleteText = DetailsIncomplete
            ? "Часть структурированных деталей недоступна; точный текст ниже обязателен."
            : string.Empty;
        ConsequenceSummary = confirmation.ConsequenceSummary;
        CancellationMeaning = confirmation.CancellationMeaning;
    }

    public string ActionText { get; }

    public string OriginText { get; }

    public string HeaderMetaText { get; }

    public string RiskText { get; }

    public bool IsErrorRisk { get; }

    public bool IsWarningRisk { get; }

    public bool IsSuccessRisk { get; }

    public bool IsInfoRisk { get; }

    public string TargetText { get; }

    public string ScopeText { get; }

    public bool HasScopeText { get; }

    public string SafetyFactsText { get; }

    public bool HasSafetyFactsText { get; }

    public bool DetailsIncomplete { get; }

    public string DetailsIncompleteText { get; }

    public string ConsequenceSummary { get; }

    public string CancellationMeaning { get; }

    private static string BuildScopeText(OperatorConfirmationSnapshot confirmation)
    {
        var parts = new List<string>();
        if (confirmation.AffectedItemCount is not null)
        {
            parts.Add(FormatCount(confirmation.AffectedItemCount.Value, "объект", "объекта", "объектов"));
        }

        if (confirmation.AffectedByteCount is not null)
        {
            parts.Add("объём: " + FormatBytes(confirmation.AffectedByteCount.Value));
        }

        if (confirmation.PlanStepCount is not null)
        {
            parts.Add(FormatCount(confirmation.PlanStepCount.Value, "шаг", "шага", "шагов"));
        }

        if (confirmation.TargetPaths.Count > 1)
        {
            parts.Add(FormatCount(confirmation.TargetPaths.Count, "путь", "пути", "путей"));
        }

        if (!string.IsNullOrWhiteSpace(confirmation.TrustedRootPath))
        {
            parts.Add("корень: " + confirmation.TrustedRootPath);
        }

        return string.Join(" · ", parts);
    }

    private static string BuildSafetyFactsText(OperatorConfirmationSnapshot confirmation)
    {
        var facts = new List<string>();
        if (confirmation.Destructive == true)
        {
            facts.Add("деструктивно");
        }

        if (confirmation.Irreversible == true)
        {
            facts.Add("необратимо");
        }

        if (confirmation.InputInjection == true)
        {
            facts.Add("реальный ввод в другую программу");
        }

        if (confirmation.LocalVisualVerification == true)
        {
            facts.Add("локальная проверка пикселей без сохранения изображения");
        }

        if (confirmation.ExternalTransmissionPossible == true)
        {
            facts.Add("возможна внешняя передача");
        }

        if (confirmation.FileMutation == true)
        {
            facts.Add("изменяет файлы");
        }

        if (confirmation.PartialMutationPossible == true)
        {
            facts.Add("возможны частичные изменения");
        }

        if (confirmation.AdditionalExactConfirmationsPossible == true)
        {
            facts.Add("могут потребоваться дополнительные точные подтверждения");
        }
        else if (confirmation.AdditionalExactConfirmationsPossible is null)
        {
            facts.Add("наличие дополнительных подтверждений неизвестно");
        }

        return string.Join(" · ", facts);
    }

    private static string FormatCount(int count, string one, string few, string many)
    {
        var abs = Math.Abs(count);
        var lastTwo = abs % 100;
        var lastOne = abs % 10;
        var noun = lastTwo is >= 11 and <= 14
            ? many
            : lastOne == 1 ? one
            : lastOne is >= 2 and <= 4 ? few
            : many;
        return count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + noun;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " Б";
        }

        if (bytes < 1024 * 1024)
        {
            return (bytes / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " КБ";
        }

        return (bytes / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " МБ";
    }

    private static string OriginLabel(OperatorConfirmationOrigin origin) => origin switch
    {
        OperatorConfirmationOrigin.DirectCommand => "прямая команда",
        OperatorConfirmationOrigin.AutonomousStep => "шаг автономного плана",
        OperatorConfirmationOrigin.AutonomousPlanApproval => "запуск автономного плана",
        OperatorConfirmationOrigin.MemoryPanel => "локальная память",
        OperatorConfirmationOrigin.AuditPanel => "журнал активности",
        _ => "источник неизвестен",
    };

    private static string ActionLabel(OperatorConfirmationActionKind actionKind) => actionKind switch
    {
        OperatorConfirmationActionKind.FileOpen => "открытие файла или папки",
        OperatorConfirmationActionKind.FileCreate => "создание файла или папки",
        OperatorConfirmationActionKind.FileModify => "изменение файла",
        OperatorConfirmationActionKind.FileCopyMove => "копирование или перемещение файлов",
        OperatorConfirmationActionKind.FileDelete => "удаление файла или папки",
        OperatorConfirmationActionKind.ArchiveCreate => "создание архива",
        OperatorConfirmationActionKind.ArchiveExtract => "распаковка архива",
        OperatorConfirmationActionKind.DocumentConversion => "преобразование документов",
        OperatorConfirmationActionKind.FolderOrganization => "организация папки",
        OperatorConfirmationActionKind.DuplicateQuarantine => "карантин дубликатов",
        OperatorConfirmationActionKind.UndoOperation => "отмена прошлой операции",
        OperatorConfirmationActionKind.BackupRestore => "восстановление резервной копии",
        OperatorConfirmationActionKind.NetworkAccess => "обращение к внешнему ресурсу",
        OperatorConfirmationActionKind.InputInjection => "ввод в другую программу",
        OperatorConfirmationActionKind.WindowControl => "изменение окна",
        OperatorConfirmationActionKind.ProcessControl => "завершение процесса",
        OperatorConfirmationActionKind.ShellExecution => "выполнение shell-команды",
        OperatorConfirmationActionKind.ApplicationLaunch => "запуск приложения",
        OperatorConfirmationActionKind.ClipboardReplace => "замена буфера обмена",
        OperatorConfirmationActionKind.SystemSetting => "изменение системной настройки",
        OperatorConfirmationActionKind.MemoryDelete => "удаление записи памяти",
        OperatorConfirmationActionKind.MemoryClear => "очистка локальной памяти",
        OperatorConfirmationActionKind.AuditHistoryClear => "очистка журнала задач",
        OperatorConfirmationActionKind.AutonomousPlanExecution => "выполнение автономного плана",
        OperatorConfirmationActionKind.RecoveryPlanExecution => "выполнение плана восстановления",
        OperatorConfirmationActionKind.OtherToolAction => "действие инструмента",
        _ => "действие не классифицировано",
    };
}
