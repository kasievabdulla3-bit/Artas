namespace Artas.Presentation.ViewModels;

public sealed class OperatorPrivacyAuditEventItemViewModel
{
    public OperatorPrivacyAuditEventItemViewModel(OperatorPrivacyAuditEvent auditEvent)
    {
        TimestampText = auditEvent.Timestamp.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        KindText = KindLabel(auditEvent.Kind);
        ProviderText = auditEvent.Provider;
        ModeText = ModeLabel(auditEvent.PrivacyMode);
        HeaderMetaText = TimestampText + " · " + ProviderText + " · режим " + ModeText;
        DecisionText = auditEvent.Decision switch
        {
            OperatorPrivacyEventDecision.Blocked => "заблокировано",
            OperatorPrivacyEventDecision.Unknown => "решение неизвестно",
            _ => "передано",
        };
        IsError = auditEvent.Severity == OperatorPrivacyEventSeverity.Error
            || auditEvent.RedactionOutcome is OperatorPrivacyRedactionOutcome.ScanIncomplete or OperatorPrivacyRedactionOutcome.SecretsDetectedNotRedacted;
        IsWarning = !IsError && (auditEvent.Severity == OperatorPrivacyEventSeverity.Warning || auditEvent.Decision == OperatorPrivacyEventDecision.Blocked);
        IsInfo = !IsError && !IsWarning && auditEvent.Decision == OperatorPrivacyEventDecision.AllowedWithRedaction;
        IsSuccess = !IsError && !IsWarning && !IsInfo;
        IsAllowed = auditEvent.Decision is OperatorPrivacyEventDecision.Allowed or OperatorPrivacyEventDecision.AllowedWithRedaction;
        IsBlocked = auditEvent.Decision == OperatorPrivacyEventDecision.Blocked;
        TitleText = DecisionText + " · " + ProviderText;
        DestinationText = DestinationLabel(auditEvent.DestinationClass);
        DataText = DataLabel(auditEvent.DataClass);
        RedactionText = RedactionLabel(auditEvent.RedactionOutcome);
        TransferText = TransferLabel(auditEvent);
        DetailText = KindText
            + " · режим " + ModeText
            + " · " + auditEvent.TransmittedChars + "/" + auditEvent.OriginalChars + " симв."
            + " · редактирований: " + auditEvent.RedactionCount;
        FindingsText = auditEvent.SecretFindingCount == 0
            ? "признаки секретов не обнаружены"
            : "признаки секретов: " + auditEvent.SecretFindingCount + FindingKindsLabel(auditEvent.FindingKinds);
        ReasonText = auditEvent.ReasonSummary;
        RecoveryHint = auditEvent.RecoveryHint;
        HasRecoveryHint = !string.IsNullOrWhiteSpace(auditEvent.RecoveryHint);

        var truthParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(auditEvent.RunId))
        {
            truthParts.Add("запуск: " + auditEvent.RunId);
        }
        else if (auditEvent.CorrelationUnavailable)
        {
            truthParts.Add("связь с запуском недоступна");
        }

        if (auditEvent.ContextMetadataUnavailable)
        {
            truthParts.Add("состав контекста неизвестен");
        }

        TruthMetaText = string.Join(" · ", truthParts);
        HasTruthMetaText = truthParts.Count != 0;
        TextFallback = auditEvent.TextFallback;
        ShowTextFallback = auditEvent.Kind == OperatorPrivacyEventKind.Unknown
            || auditEvent.DestinationClass == OperatorPrivacyDestinationClass.Unknown
            || auditEvent.DataClass == OperatorPrivacyDataClass.Unknown
            || auditEvent.RedactionOutcome == OperatorPrivacyRedactionOutcome.Unknown;
    }

    public string TimestampText { get; }

    public string KindText { get; }

    public string ProviderText { get; }

    public string ModeText { get; }

    public string HeaderMetaText { get; }

    public string DecisionText { get; }

    public bool IsSuccess { get; }

    public bool IsInfo { get; }

    public bool IsWarning { get; }

    public bool IsError { get; }

    public bool IsAllowed { get; }

    public bool IsBlocked { get; }

    public string TitleText { get; }

    public string DestinationText { get; }

    public string DataText { get; }

    public string RedactionText { get; }

    public string TransferText { get; }

    public string DetailText { get; }

    public string FindingsText { get; }

    public string ReasonText { get; }

    public bool HasReason => !string.IsNullOrWhiteSpace(ReasonText);

    public string? RecoveryHint { get; }

    public bool HasRecoveryHint { get; }

    public string TruthMetaText { get; }

    public bool HasTruthMetaText { get; }

    public string TextFallback { get; }

    public bool ShowTextFallback { get; }

    private static string TransferLabel(OperatorPrivacyAuditEvent auditEvent)
    {
        var volume = auditEvent.TransmittedChars + "/" + auditEvent.OriginalChars + " симв.";
        return auditEvent.WasMinimized switch
        {
            true => "минимизировано · " + volume,
            false => volume + " · без минимизации",
            _ => volume + " · минимизация неизвестна",
        };
    }

    private static string FindingKindsLabel(IReadOnlyList<string> findingKinds)
    {
        if (findingKinds.Count == 0)
        {
            return string.Empty;
        }

        return " (" + string.Join(", ", findingKinds.Select(FindingLabel).Distinct(StringComparer.Ordinal)) + ")";
    }

    private static string KindLabel(OperatorPrivacyEventKind kind) => kind switch
    {
        OperatorPrivacyEventKind.AiReasoning => "AI-рассуждение",
        OperatorPrivacyEventKind.ModelDownload => "загрузка модели",
        OperatorPrivacyEventKind.WebpageFetch => "чтение веб-страницы",
        OperatorPrivacyEventKind.WebSearch => "поиск в интернете",
        OperatorPrivacyEventKind.ExternalTransmission => "внешняя передача",
        _ => "тип события неизвестен",
    };

    private static string DestinationLabel(OperatorPrivacyDestinationClass destination) => destination switch
    {
        OperatorPrivacyDestinationClass.CloudAiProvider => "облачный AI-провайдер",
        OperatorPrivacyDestinationClass.ModelArtifactHost => "хост модели",
        OperatorPrivacyDestinationClass.WebContentHost => "веб-сервер",
        OperatorPrivacyDestinationClass.WebSearchProvider => "поисковый провайдер",
        _ => "назначение неизвестно",
    };

    private static string DataLabel(OperatorPrivacyDataClass dataClass) => dataClass switch
    {
        OperatorPrivacyDataClass.UserPromptOrObjective => "prompt или цель пользователя",
        OperatorPrivacyDataClass.FileFolderWindowContext => "локальный контекст файлов/окон",
        OperatorPrivacyDataClass.MemoryContext => "локальная память",
        OperatorPrivacyDataClass.MixedLocalContext => "смешанный локальный контекст",
        OperatorPrivacyDataClass.WebQueryOrUrl => "веб-запрос или URL",
        OperatorPrivacyDataClass.RemoteArtifactMetadata => "метаданные модели",
        _ => "тип данных неизвестен",
    };

    private static string RedactionLabel(OperatorPrivacyRedactionOutcome outcome) => outcome switch
    {
        OperatorPrivacyRedactionOutcome.NoSecretsDetected => "секреты не обнаружены",
        OperatorPrivacyRedactionOutcome.SecretsRedacted => "секреты скрыты",
        OperatorPrivacyRedactionOutcome.SecretsDetectedNotRedacted => "секреты обнаружены, но не скрыты",
        OperatorPrivacyRedactionOutcome.ScanIncomplete => "проверка секретов не завершена",
        _ => "исход редактирования неизвестен",
    };

    private static string ModeLabel(string mode) => mode switch
    {
        "local_only" => "только локально",
        "privacy_first" => "сначала приватность",
        "hybrid" => "гибрид",
        "custom" => "настраиваемые правила",
        _ => mode,
    };

    private static string FindingLabel(string kind) => kind switch
    {
        "api_key" or "openai_key" or "google_api_key" => "API-ключ",
        "aws_key" => "ключ AWS",
        "bearer" => "Bearer-токен",
        "private_key" => "приватный ключ",
        "password_assignment" => "пароль или секрет в тексте",
        "github_token" => "токен GitHub",
        "slack_token" => "токен Slack",
        "telegram_bot_token" => "токен Telegram-бота",
        "jwt" => "JWT",
        "scan_timeout" => "проверка не завершилась вовремя",
        _ => kind,
    };
}
