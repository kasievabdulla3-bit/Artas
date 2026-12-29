using System.Security.Cryptography;
using System.Text;
using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Presentation.ViewModels;

public static class OperatorPrivacyAuditProjector
{
    public static OperatorPrivacyAuditSnapshot Project(PrivacyAuditSnapshot snapshot, int displayLimit)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.ReadError)
        {
            return OperatorPrivacyAuditSnapshot.Unavailable("privacy-журнал повреждён или не читается");
        }

        var events = snapshot.Events.Take(Math.Max(0, displayLimit)).Select(ProjectEvent).ToArray();
        var state = snapshot.InvalidLines > 0 || snapshot.Truncated || snapshot.RetentionTruncated
            ? OperatorPrivacyAuditState.Degraded
            : events.Length == 0 ? OperatorPrivacyAuditState.Empty : OperatorPrivacyAuditState.Available;
        return new OperatorPrivacyAuditSnapshot(
            Array.AsReadOnly(events),
            state,
            snapshot.Truncated,
            snapshot.RetentionTruncated,
            snapshot.RetentionMarkerCount,
            snapshot.Events.Count > events.Length,
            snapshot.InvalidLines,
            null);
    }

    private static OperatorPrivacyAuditEvent ProjectEvent(PrivacyAuditEvent auditEvent)
    {
        var provider = SafeText(auditEvent.Provider, 80);
        var privacyMode = SafeText(auditEvent.Mode, 40);
        var reason = SafeText(auditEvent.Reason, 320);
        var correlationId = SafeText(auditEvent.CorrelationId ?? string.Empty, 80);
        var findingKinds = auditEvent.Findings.Select(finding => SafeText(finding.Kind, 50)).Distinct(StringComparer.Ordinal).ToArray();
        var scanIncomplete = findingKinds.Contains("scan_timeout", StringComparer.Ordinal);
        var decision = !auditEvent.Allowed
            ? OperatorPrivacyEventDecision.Blocked
            : auditEvent.Redactions > 0 ? OperatorPrivacyEventDecision.AllowedWithRedaction : OperatorPrivacyEventDecision.Allowed;
        var severity = scanIncomplete
            ? OperatorPrivacyEventSeverity.Error
            : !auditEvent.Allowed ? OperatorPrivacyEventSeverity.Warning : OperatorPrivacyEventSeverity.Info;
        var legacy = new PrivacyAuditEventItemViewModel(auditEvent);
        var fallback = string.Join('\n', new[]
        {
            legacy.TitleText,
            legacy.DetailText,
            legacy.FindingsText,
            legacy.ReasonText,
        }.Where(text => !string.IsNullOrWhiteSpace(text)));
        return new OperatorPrivacyAuditEvent(
            StableEventId(auditEvent),
            ClassifyKind(auditEvent),
            severity,
            decision,
            auditEvent.Timestamp,
            correlationId.Length == 0 ? null : correlationId,
            provider,
            privacyMode,
            ClassifyDestination(auditEvent.Provider),
            ClassifyData(auditEvent),
            ClassifyRedaction(auditEvent, scanIncomplete),
            auditEvent.ContainsFileContext,
            auditEvent.ContainsMemoryContext,
            auditEvent.Minimized,
            auditEvent.OriginalChars,
            auditEvent.TransmittedChars,
            auditEvent.Redactions,
            auditEvent.Findings.Sum(finding => finding.Count),
            Array.AsReadOnly(findingKinds),
            reason,
            RecoveryHint(auditEvent),
            correlationId.Length == 0,
            auditEvent.ContainsFileContext is null || auditEvent.ContainsMemoryContext is null,
            fallback);
    }

    private static OperatorPrivacyEventKind ClassifyKind(PrivacyAuditEvent auditEvent)
    {
        if (auditEvent.Purpose == "chat" && auditEvent.Provider == "deepseek")
        {
            return OperatorPrivacyEventKind.AiReasoning;
        }

        if (auditEvent.Purpose == "model_bootstrap" || auditEvent.Provider == "huggingface")
        {
            return OperatorPrivacyEventKind.ModelDownload;
        }

        if (auditEvent.Purpose == "webpage_fetch_attempt" || auditEvent.Provider == "web-fetch")
        {
            return OperatorPrivacyEventKind.WebpageFetch;
        }

        if (auditEvent.Purpose == "web_search_results" || auditEvent.Provider == "bing-search")
        {
            return OperatorPrivacyEventKind.WebSearch;
        }

        return auditEvent.Allowed ? OperatorPrivacyEventKind.ExternalTransmission : OperatorPrivacyEventKind.Unknown;
    }

    private static OperatorPrivacyDestinationClass ClassifyDestination(string provider) => provider switch
    {
        "deepseek" => OperatorPrivacyDestinationClass.CloudAiProvider,
        "huggingface" => OperatorPrivacyDestinationClass.ModelArtifactHost,
        "web-fetch" => OperatorPrivacyDestinationClass.WebContentHost,
        "bing-search" => OperatorPrivacyDestinationClass.WebSearchProvider,
        _ => OperatorPrivacyDestinationClass.Unknown,
    };

    private static OperatorPrivacyDataClass ClassifyData(PrivacyAuditEvent auditEvent)
    {
        if (auditEvent.Purpose == "model_bootstrap")
        {
            return OperatorPrivacyDataClass.RemoteArtifactMetadata;
        }

        if (auditEvent.Purpose is "webpage_fetch_attempt" or "web_search_results")
        {
            return OperatorPrivacyDataClass.WebQueryOrUrl;
        }

        if (auditEvent.ContainsFileContext is null || auditEvent.ContainsMemoryContext is null)
        {
            return OperatorPrivacyDataClass.Unknown;
        }

        return (auditEvent.ContainsFileContext.Value, auditEvent.ContainsMemoryContext.Value) switch
        {
            (true, true) => OperatorPrivacyDataClass.MixedLocalContext,
            (true, false) => OperatorPrivacyDataClass.FileFolderWindowContext,
            (false, true) => OperatorPrivacyDataClass.MemoryContext,
            (false, false) when auditEvent.Purpose == "chat" => OperatorPrivacyDataClass.UserPromptOrObjective,
            _ => OperatorPrivacyDataClass.Unknown,
        };
    }

    private static OperatorPrivacyRedactionOutcome ClassifyRedaction(PrivacyAuditEvent auditEvent, bool scanIncomplete)
    {
        if (scanIncomplete)
        {
            return OperatorPrivacyRedactionOutcome.ScanIncomplete;
        }

        if (auditEvent.Redactions > 0)
        {
            return OperatorPrivacyRedactionOutcome.SecretsRedacted;
        }

        return auditEvent.Findings.Count == 0
            ? OperatorPrivacyRedactionOutcome.NoSecretsDetected
            : OperatorPrivacyRedactionOutcome.SecretsDetectedNotRedacted;
    }

    private static string? RecoveryHint(PrivacyAuditEvent auditEvent)
    {
        if (auditEvent.Allowed)
        {
            return null;
        }

        if (auditEvent.Reason.Contains("local_only", StringComparison.Ordinal) || auditEvent.Reason.Contains("внешние AI-запросы", StringComparison.Ordinal))
        {
            return "Используйте локальный маршрут или осознанно разрешите внешние запросы в настройках приватности.";
        }

        if (auditEvent.Reason.Contains("файлов/папок/окон", StringComparison.Ordinal) || auditEvent.Reason.Contains("локальную память", StringComparison.Ordinal))
        {
            return "Уберите локальный контекст из запроса или измените privacy-режим только если передача осознанно допустима.";
        }

        if (auditEvent.Reason.Contains("секрет", StringComparison.OrdinalIgnoreCase))
        {
            return "Удалите секреты из запроса; не вставляйте ключи и пароли в команды.";
        }

        return "Проверьте privacy-режим и повторите запрос только после осознанного изменения политики.";
    }

    private static string SafeText(string text, int maxChars) =>
        ExternalTextSanitizer.SanitizeSingleLine(PrivacyGateway.Redact(text).Text, maxChars);

    private static string StableEventId(PrivacyAuditEvent auditEvent)
    {
        var identity = string.Join('|',
            auditEvent.Timestamp.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
            auditEvent.Allowed,
            SafeText(auditEvent.Provider, 80),
            SafeText(auditEvent.Purpose, 120),
            SafeText(auditEvent.Mode, 40),
            auditEvent.OriginalChars,
            auditEvent.TransmittedChars,
            auditEvent.Redactions,
            SafeText(auditEvent.Reason, 320),
            auditEvent.PayloadFingerprint);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
    }
}
