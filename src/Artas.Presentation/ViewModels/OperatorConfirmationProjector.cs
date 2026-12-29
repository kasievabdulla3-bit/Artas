using System.Collections.ObjectModel;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;

namespace Artas.Presentation.ViewModels;

public static class OperatorConfirmationProjector
{
    public static OperatorConfirmationSnapshot ForToolConfirmation(
        string toolName,
        ToolDefinition? definition,
        ToolConfirmationFacts? facts,
        string? exactTarget,
        string exactTextFallback,
        OperatorConfirmationOrigin origin)
    {
        var actionKind = definition is null ? OperatorConfirmationActionKind.Unknown : ClassifyTool(toolName);
        var target = SafeText(facts?.Target ?? exactTarget, 700);
        var risk = MapRisk(definition?.RiskLevel);
        var destructive = definition is null ? (bool?)null : definition.RiskLevel == ToolRiskLevel.Destructive;
        var inputInjection = facts?.InputInjection ?? definition?.CanInjectInput;
        var fileMutation = definition?.TouchesFiles;
        var externalTransmission = definition?.UsesNetwork;
        var snapshot = new OperatorConfirmationSnapshot(
            OperatorConfirmationKind.ToolAction,
            origin,
            actionKind,
            risk,
            OperatorConfirmationPlanPurpose.None,
            SafeText(toolName, 80),
            target,
            null,
            CopyPaths(facts?.TargetPaths),
            facts?.ItemCount,
            facts?.ByteCount,
            null,
            destructive,
            facts?.Irreversible,
            inputInjection,
            externalTransmission,
            fileMutation,
            facts?.PartialMutationPossible,
            false,
            SafeText(facts?.ConsequenceSummary, 500) ?? ConsequenceFor(actionKind, destructive, inputInjection, externalTransmission, fileMutation),
            SafeText(facts?.CancellationMeaning, 400) ?? "До этого подтверждения действие не выполнялось; отмена не применяет его.",
            true,
            definition is null || actionKind == OperatorConfirmationActionKind.Unknown || target is null,
            exactTextFallback);
        return snapshot with { LocalVisualVerification = facts?.LocalVisualVerification };
    }

    public static OperatorConfirmationSnapshot ForPlanApproval(
        string objective,
        IReadOnlyList<AutonomousStep> plan,
        OperatorConfirmationPlanPurpose purpose,
        string? trustedRootPath,
        Func<string?, ToolDefinition?> definitionLookup,
        string exactTextFallback)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(definitionLookup);
        var definitions = plan.Select(step => step.Tool is null ? null : definitionLookup(step.Tool)).ToArray();
        var unknownDefinitions = definitions.Any(definition => definition is null);
        var risk = MaxRisk(definitions);
        var destructive = definitions.Any(definition => definition?.RiskLevel == ToolRiskLevel.Destructive)
            ? true
            : unknownDefinitions ? (bool?)null : false;
        var inputInjection = AnyFlag(definitions, definition => definition.CanInjectInput, unknownDefinitions);
        var fileMutation = AnyFlag(definitions, definition => definition.TouchesFiles, unknownDefinitions);
        var externalTransmission = AnyFlag(definitions, definition => definition.UsesNetwork, unknownDefinitions);
        var mutating = destructive == true || inputInjection == true || fileMutation == true || externalTransmission == true;
        var actionKind = purpose == OperatorConfirmationPlanPurpose.Recovery
            ? OperatorConfirmationActionKind.RecoveryPlanExecution
            : OperatorConfirmationActionKind.AutonomousPlanExecution;
        var targetPaths = EmptyPaths();
        var recovery = purpose == OperatorConfirmationPlanPurpose.Recovery;
        return new OperatorConfirmationSnapshot(
            OperatorConfirmationKind.AutonomousPlan,
            OperatorConfirmationOrigin.AutonomousPlanApproval,
            actionKind,
            risk,
            purpose,
            null,
            SafeText(objective, 500),
            SafeText(trustedRootPath, 700),
            targetPaths,
            null,
            null,
            plan.Count,
            destructive,
            destructive == true
                ? true
                : unknownDefinitions || inputInjection == true || fileMutation == true || externalTransmission == true ? null : false,
            inputInjection,
            externalTransmission,
            fileMutation,
            mutating && plan.Count > 1,
            unknownDefinitions
                ? null
                : definitions.Any(definition => definition is not null && AdditionalToolConfirmationsPossible(definition)),
            recovery
                ? "Подтверждение запустит отдельный план восстановления; уже выполненные шаги исходного плана не откатываются автоматически."
                : "Подтверждение запустит выполнение всего показанного автономного плана; рискованные шаги могут потребовать отдельного точного подтверждения.",
            recovery
                ? "Отмена не выполняет ни один шаг восстановления, но не откатывает изменения, которые могли уже произойти до сбоя."
                : "Отмена не выполняет ни один шаг плана.",
            true,
            unknownDefinitions || plan.Count == 0,
            exactTextFallback);
    }

    public static OperatorConfirmationSnapshot ForMemoryConfirmation(
        OperatorConfirmationActionKind actionKind,
        string? targetSummary,
        int? affectedItemCount,
        bool clearCreatesRedactedBackup,
        string exactTextFallback)
    {
        var clear = actionKind == OperatorConfirmationActionKind.MemoryClear;
        return new OperatorConfirmationSnapshot(
            OperatorConfirmationKind.MemoryOperation,
            OperatorConfirmationOrigin.MemoryPanel,
            actionKind,
            OperatorConfirmationRisk.Destructive,
            OperatorConfirmationPlanPurpose.None,
            null,
            SafeText(targetSummary, 500),
            null,
            EmptyPaths(),
            affectedItemCount,
            null,
            null,
            true,
            true,
            false,
            false,
            true,
            false,
            false,
            clear
                ? clearCreatesRedactedBackup
                    ? "Локальная память будет заменена пустым состоянием; перед этим Artas создаст резервную копию со скрытыми секретами."
                    : "Вся локальная память будет удалена и больше не будет использоваться как контекст."
                : "Выбранная запись будет удалена из локальной памяти и больше не будет использоваться как контекст.",
            "Отмена не изменяет локальную память.",
            true,
            targetSummary is null && actionKind != OperatorConfirmationActionKind.MemoryClear,
            exactTextFallback);
    }

    public static OperatorConfirmationSnapshot ForTaskHistoryClear(string exactTextFallback) =>
        new(
            OperatorConfirmationKind.TaskHistoryClear,
            OperatorConfirmationOrigin.AuditPanel,
            OperatorConfirmationActionKind.AuditHistoryClear,
            OperatorConfirmationRisk.Destructive,
            OperatorConfirmationPlanPurpose.None,
            null,
            "локальный журнал автономных задач",
            null,
            EmptyPaths(),
            null,
            null,
            null,
            true,
            true,
            false,
            false,
            true,
            false,
            false,
            "Локальный журнал целей, планов, статусов, шагов и длительности автономных задач будет удалён без резервной копии.",
            "Отмена не удаляет журнал.",
            true,
            true,
            exactTextFallback);

    private static bool AdditionalToolConfirmationsPossible(ToolDefinition? definition) =>
        definition is not null && (definition.CanInjectInput || definition.RiskLevel is ToolRiskLevel.Destructive or ToolRiskLevel.ExternalEffect);

    private static bool? AnyFlag(IReadOnlyList<ToolDefinition?> definitions, Func<ToolDefinition, bool> selector, bool unknownDefinitions)
    {
        if (definitions.Any(definition => definition is not null && selector(definition)))
        {
            return true;
        }

        return unknownDefinitions ? null : false;
    }

    private static OperatorConfirmationRisk MaxRisk(IReadOnlyList<ToolDefinition?> definitions)
    {
        if (definitions.Any(definition => definition?.RiskLevel == ToolRiskLevel.Destructive))
        {
            return OperatorConfirmationRisk.Destructive;
        }

        if (definitions.Any(definition => definition?.RiskLevel == ToolRiskLevel.ExternalEffect))
        {
            return OperatorConfirmationRisk.ExternalEffect;
        }

        if (definitions.Any(definition => definition?.RiskLevel == ToolRiskLevel.LocalMutation))
        {
            return OperatorConfirmationRisk.LocalMutation;
        }

        if (definitions.Any(definition => definition?.RiskLevel == ToolRiskLevel.ReadOnly))
        {
            return definitions.Any(definition => definition is null) ? OperatorConfirmationRisk.Unknown : OperatorConfirmationRisk.ReadOnly;
        }

        return OperatorConfirmationRisk.Unknown;
    }

    private static OperatorConfirmationRisk MapRisk(ToolRiskLevel? risk) => risk switch
    {
        ToolRiskLevel.ReadOnly => OperatorConfirmationRisk.ReadOnly,
        ToolRiskLevel.LocalMutation => OperatorConfirmationRisk.LocalMutation,
        ToolRiskLevel.ExternalEffect => OperatorConfirmationRisk.ExternalEffect,
        ToolRiskLevel.Destructive => OperatorConfirmationRisk.Destructive,
        _ => OperatorConfirmationRisk.Unknown,
    };

    private static OperatorConfirmationActionKind ClassifyTool(string toolName) => toolName switch
    {
        "open_file" or "open_folder" => OperatorConfirmationActionKind.FileOpen,
        "create_file" or "create_folder" => OperatorConfirmationActionKind.FileCreate,
        "append_file" or "replace_in_file" => OperatorConfirmationActionKind.FileModify,
        "copy_path" or "move_path" => OperatorConfirmationActionKind.FileCopyMove,
        "delete_path" => OperatorConfirmationActionKind.FileDelete,
        "create_archive" => OperatorConfirmationActionKind.ArchiveCreate,
        "extract_archive" => OperatorConfirmationActionKind.ArchiveExtract,
        "convert_document" or "convert_folder_documents" => OperatorConfirmationActionKind.DocumentConversion,
        "restore_document_backup" => OperatorConfirmationActionKind.BackupRestore,
        "open_url" or "fetch_webpage" or "extract_webpage_contacts" or "search_webpage_text" or "search_web" or "search_web_results" => OperatorConfirmationActionKind.NetworkAccess,
        "type_text" or "press_keys" or "click_cursor" or "click_element" or "move_cursor" => OperatorConfirmationActionKind.InputInjection,
        "close_window" or "focus_window" or "minimize_active_window" or "maximize_active_window" or "restore_active_window" or "snap_active_window" => OperatorConfirmationActionKind.WindowControl,
        "terminate_process" => OperatorConfirmationActionKind.ProcessControl,
        "run_shell_command" => OperatorConfirmationActionKind.ShellExecution,
        "launch_app" => OperatorConfirmationActionKind.ApplicationLaunch,
        "set_clipboard" => OperatorConfirmationActionKind.ClipboardReplace,
        "set_volume" or "change_volume" or "unmute_volume" => OperatorConfirmationActionKind.SystemSetting,
        "forget_fact" => OperatorConfirmationActionKind.MemoryDelete,
        "clear_memory" => OperatorConfirmationActionKind.MemoryClear,
        null => OperatorConfirmationActionKind.Unknown,
        _ => OperatorConfirmationActionKind.OtherToolAction,
    };

    private static string ConsequenceFor(
        OperatorConfirmationActionKind actionKind,
        bool? destructive,
        bool? inputInjection,
        bool? externalTransmission,
        bool? fileMutation)
    {
        if (inputInjection == true)
        {
            return "Действие введёт реальные события в другую программу и может активировать её команды или изменить её состояние.";
        }

        if (externalTransmission == true)
        {
            return "Действие использует сетевой адрес или внешний ресурс; точный адрес показан в тексте подтверждения.";
        }

        return actionKind switch
        {
            OperatorConfirmationActionKind.FileDelete => "Точная цель будет удалена; это действие нельзя отменить автоматически.",
            OperatorConfirmationActionKind.FileModify => "Существующий файл будет изменён.",
            OperatorConfirmationActionKind.FileCopyMove => "Файлы или папки будут скопированы либо перемещены в показанные расположения.",
            OperatorConfirmationActionKind.FileCreate => "Будет создан новый файл или папка.",
            OperatorConfirmationActionKind.ArchiveCreate => "Будет создан новый архив.",
            OperatorConfirmationActionKind.ArchiveExtract => "Содержимое архива будет распаковано в показанное расположение.",
            OperatorConfirmationActionKind.DocumentConversion => "Будут созданы converted-документы.",
            OperatorConfirmationActionKind.FolderOrganization => "Файлы будут перемещены по type-папкам без удаления.",
            OperatorConfirmationActionKind.DuplicateQuarantine => "Лишние точные копии будут перемещены в quarantine без удаления.",
            OperatorConfirmationActionKind.UndoOperation => "Artas попытается вернуть ранее перемещённые файлы после повторной проверки их состояния.",
            OperatorConfirmationActionKind.BackupRestore => "Файл будет восстановлен из выбранной локальной резервной копии; текущее состояние сначала сохраняется.",
            OperatorConfirmationActionKind.ProcessControl => "Процесс получит SIGTERM; несохранённые данные приложения могут быть потеряны.",
            OperatorConfirmationActionKind.ShellExecution => "Команда будет выполнена локальной shell внутри доверенной папки с ограничениями политики.",
            OperatorConfirmationActionKind.ApplicationLaunch => "Будет запущен локальный исполняемый файл или приложение.",
            OperatorConfirmationActionKind.ClipboardReplace => "Текущее содержимое буфера обмена будет заменено.",
            OperatorConfirmationActionKind.WindowControl => "Состояние показанного окна будет изменено.",
            OperatorConfirmationActionKind.FileOpen => "Файл будет открыт в системном приложении; активное содержимое может выполняться этим приложением.",
            _ when destructive == true => "Действие может необратимо изменить локальные данные или состояние системы.",
            _ when fileMutation == true => "Действие изменит файлы или папки.",
            _ => "Подробные последствия недоступны в structured metadata; точный backend-текст ниже является обязательным источником.",
        };
    }

    private static ReadOnlyCollection<string> CopyPaths(IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Count == 0)
        {
            return EmptyPaths();
        }

        return Array.AsReadOnly(paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => SafeText(path, 700)!).Where(path => path.Length != 0).Distinct(StringComparer.Ordinal).ToArray());
    }

    private static ReadOnlyCollection<string> EmptyPaths() => Array.AsReadOnly(Array.Empty<string>());

    private static string? SafeText(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(text), maxChars);
    }
}
