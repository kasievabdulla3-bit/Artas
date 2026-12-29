using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Presentation.ViewModels;

public sealed class PrivacyAuditEventItemViewModel
{
    public PrivacyAuditEventItemViewModel(PrivacyAuditEvent auditEvent)
    {
        TimestampText = auditEvent.Timestamp.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        DecisionText = auditEvent.Allowed ? "передано" : "заблокировано";
        IsAllowed = auditEvent.Allowed;
        ProviderText = SafeText(auditEvent.Provider, 80);
        TitleText = DecisionText + " · " + ProviderText;
        DetailText = PurposeLabel(auditEvent.Purpose)
            + " · режим " + ModeLabel(auditEvent.Mode)
            + " · " + auditEvent.TransmittedChars + "/" + auditEvent.OriginalChars + " симв."
            + " · редактирований: " + auditEvent.Redactions;
        FindingsText = auditEvent.Findings.Count == 0
            ? "признаки секретов не обнаружены"
            : "признаки: " + string.Join(", ", auditEvent.Findings.Select(finding => FindingLabel(finding.Kind) + " ×" + finding.Count));
        ReasonText = SafeText(auditEvent.Reason, 320);
    }

    public string TimestampText { get; }

    public string DecisionText { get; }

    public bool IsAllowed { get; }

    public bool IsBlocked => !IsAllowed;

    public string ProviderText { get; }

    public string TitleText { get; }

    public string DetailText { get; }

    public string FindingsText { get; }

    public string ReasonText { get; }

    public bool HasReason => !string.IsNullOrWhiteSpace(ReasonText);

    private static string SafeText(string text, int maxChars) =>
        ExternalTextSanitizer.SanitizeSingleLine(PrivacyGateway.Redact(text).Text, maxChars);

    private static string PurposeLabel(string purpose) => purpose switch
    {
        "chat" => "чат",
        "model_bootstrap" => "загрузка локальной модели",
        "webpage_fetch_attempt" => "чтение веб-страницы",
        "web_search_results" => "поиск в интернете",
        _ => SafeText(purpose, 80),
    };

    private static string ModeLabel(string mode) => mode switch
    {
        "local_only" => "только локально",
        "privacy_first" => "сначала приватность",
        "hybrid" => "гибрид",
        "custom" => "настраиваемые правила",
        _ => SafeText(mode, 40),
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
        "scan_timeout" => "проверка секретов не завершилась вовремя",
        _ => SafeText(kind, 50),
    };
}
