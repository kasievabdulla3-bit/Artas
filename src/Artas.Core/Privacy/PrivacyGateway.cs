using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Artas.Core.Privacy;

public sealed class PrivacyGateway
{
    public const string Redaction = "[REDACTED_SECRET]";
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly byte[] AuditHmacKey = RandomNumberGenerator.GetBytes(32);
    private static readonly (string Kind, Regex Pattern)[] SecretPatterns =
    [
        ("api_key", new Regex("""\b(?:sk|pk|api|key|token)[-_]?(?:proj|live|test)?[-_][A-Za-z0-9_-]{18,}\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)),
        ("openai_key", new Regex("""\bsk-(?:proj-)?[A-Za-z0-9_-]{20,}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("aws_key", new Regex("""\b(?:AKIA|ASIA)[A-Z0-9]{16}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("bearer", new Regex("""\bBearer\s+[A-Za-z0-9._~+/=-]{20,}\b""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)),
        ("private_key", new Regex("""-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]+?-----END [A-Z ]*PRIVATE KEY-----""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("password_assignment", new Regex("""\b(?:password|passwd|pwd|пароль|secret|token|api[_-]?key)\s*[:=]\s*['\"]?[^\s'\"]{8,}""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)),
        ("github_token", new Regex("""\b(?:ghp|github_pat)_[A-Za-z0-9_]{20,}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("google_api_key", new Regex("""\bAIza[0-9A-Za-z_-]{35}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("slack_token", new Regex("""\bxox[baprs]-[A-Za-z0-9-]{10,}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("telegram_bot_token", new Regex("""\b\d{6,12}:[A-Za-z0-9_-]{30,}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
        ("jwt", new Regex("""\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b""", RegexOptions.CultureInvariant, RegexTimeout)),
    ];

    private readonly IPrivacyAuditSink? _auditSink;
    private volatile string _mode;

    public event EventHandler<TransmissionDecision>? DecisionRecorded;

    public PrivacyGateway(string mode, int maxContextChars, PrivacyCustomRules customRules, IPrivacyAuditSink? auditSink = null)
    {
        _mode = IsValidMode(mode) ? mode : "local_only";
        MaxContextChars = Math.Clamp(maxContextChars, 100, 100000);
        CustomRules = customRules;
        _auditSink = auditSink;
    }

    public string Mode => _mode;

    public int MaxContextChars { get; }

    public PrivacyCustomRules CustomRules { get; private set; }

    public void ConfigureRules(PrivacyCustomRules rules) => CustomRules = rules;

    public bool TryUpdateMode(string mode)
    {
        if (!IsValidMode(mode))
        {
            return false;
        }

        _mode = mode;
        return true;
    }

    private static bool IsValidMode(string mode) => mode is "local_only" or "privacy_first" or "hybrid" or "custom";

    public static PrivacyGateway FromConfig(JsonObject settings, IPrivacyAuditSink? auditSink = null)
    {
        static bool Boolean(JsonObject source, string key, bool restrictive) =>
            source.TryGetPropertyValue(key, out var node) && node?.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? node!.GetValue<bool>() : restrictive;

        var mode = settings.TryGetPropertyValue("privacy_mode", out var modeNode) ? modeNode?.GetValue<string>() ?? "local_only" : "local_only";
        var maxChars = settings.TryGetPropertyValue("privacy_max_context_chars", out var maxNode)
            && maxNode?.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && maxNode.AsValue().TryGetValue<int>(out var configuredMaxChars)
                ? configuredMaxChars
                : 12000;
        var rules = new PrivacyCustomRules(
            Boolean(settings, "privacy_custom_allow_cloud", false),
            Boolean(settings, "privacy_custom_block_on_secrets", true),
            Boolean(settings, "privacy_custom_redact_secrets", true),
            Boolean(settings, "privacy_custom_allow_file_context", false),
            Boolean(settings, "privacy_custom_allow_memory_context", false));
        return new PrivacyGateway(mode, maxChars, rules, auditSink);
    }

    public static IReadOnlyList<SecretFinding> Scan(string text)
    {
        var findings = new List<SecretFinding>();
        foreach (var (kind, pattern) in SecretPatterns)
        {
            try
            {
                var count = pattern.Count(text);
                if (count != 0)
                {
                    findings.Add(new SecretFinding(kind, count));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                findings.Add(new SecretFinding("scan_timeout", 1));
            }
        }

        return findings;
    }

    public static IReadOnlyList<SecretFinding> ScanDistinct(string text)
    {
        var candidates = new List<(int Start, int End, string Kind)>();
        foreach (var (kind, pattern) in SecretPatterns)
        {
            try
            {
                foreach (Match match in pattern.Matches(text))
                {
                    candidates.Add((match.Index, match.Index + match.Length, kind));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return [new SecretFinding("scan_timeout", 1)];
            }
        }

        var occupied = new List<(int Start, int End)>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var candidate in candidates.OrderByDescending(candidate => candidate.End - candidate.Start).ThenBy(candidate => candidate.Start))
        {
            if (occupied.Any(span => candidate.Start < span.End && candidate.End > span.Start))
            {
                continue;
            }

            occupied.Add((candidate.Start, candidate.End));
            counts[candidate.Kind] = counts.GetValueOrDefault(candidate.Kind) + 1;
        }

        return counts.Select(pair => new SecretFinding(pair.Key, pair.Value)).ToArray();
    }

    public static (string Text, int Count) Redact(string text)
    {
        var output = text;
        var count = 0;
        foreach (var (_, pattern) in SecretPatterns)
        {
            try
            {
                output = pattern.Replace(output, match =>
                {
                    count++;
                    return Redaction;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                count++;
                output = Redaction;
            }
        }

        return (output, count);
    }

    public PreparedOutbound InspectOutbound(string text, string provider, string purpose, bool containsFileContext = false, bool containsMemoryContext = false, string? correlationId = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var originalChars = text.Length;
        var findings = Scan(text);
        var (redacted, redactions) = Redact(text);
        var minimized = Minimize(redacted, MaxContextChars);
        var minimizationApplied = !string.Equals(minimized, redacted, StringComparison.Ordinal);
        var transmitted = false;
        var reason = string.Empty;

        var mode = Mode;
        if (mode == "local_only")
        {
            reason = "privacy mode local_only запрещает внешние AI-запросы";
        }
        else if (mode == "custom" && !CustomRules.AllowCloud)
        {
            reason = "custom privacy rule запрещает внешние AI-запросы";
        }
        else if (containsFileContext && (mode == "privacy_first" || (mode == "custom" && !CustomRules.AllowFileContext)))
        {
            reason = "контекст содержит содержимое файлов/папок/окон; privacy policy запрещает внешнюю передачу";
        }
        else if (containsMemoryContext && (mode == "privacy_first" || (mode == "custom" && !CustomRules.AllowMemoryContext)))
        {
            reason = "контекст содержит локальную память; privacy policy запрещает внешнюю передачу";
        }
        else if (findings.Count != 0 && mode == "privacy_first")
        {
            reason = "обнаружены возможные секреты; в privacy_first запрос не отправлен";
        }
        else if (findings.Count != 0 && mode == "custom" && CustomRules.BlockOnSecrets)
        {
            reason = "custom privacy rule: секреты обнаружены, запрос не отправлен";
        }
        else
        {
            transmitted = true;
            if (mode == "custom" && !CustomRules.RedactSecrets)
            {
                minimized = Minimize(text, MaxContextChars);
                minimizationApplied = !string.Equals(minimized, text, StringComparison.Ordinal);
                redactions = 0;
            }

            reason = redactions != 0
                ? "передано после редактирования секретов"
                : minimizationApplied ? "передано с минимизацией контекста" : "передано без обнаруженных секретов";
        }

        var decision = FinishDecision(transmitted, provider, purpose, mode, originalChars, transmitted ? minimized.Length : 0, findings, redactions, reason, minimized, containsFileContext, containsMemoryContext, transmitted ? minimizationApplied : null, correlationId);
        return new PreparedOutbound(transmitted ? minimized : null, decision);
    }

    public TransmissionDecision RecordExternalTransmission(string text, string provider, string purpose, string reason)
    {
        var mode = Mode;
        var decision = new TransmissionDecision(true, provider, purpose, mode, text.Length, text.Length, Scan(text), 0, reason, string.Empty, false, false, false);
        RecordBestEffort(decision);
        return decision;
    }

    public static string Minimize(string text, int maxContextChars)
    {
        var compact = Regex.Replace(text.Trim(), "\\n{3,}", "\n\n", RegexOptions.CultureInvariant, RegexTimeout);
        var limit = Math.Clamp(maxContextChars, 100, 100000);
        return compact.Length <= limit ? compact : compact[..limit] + "\n[context truncated]";
    }

    private TransmissionDecision FinishDecision(bool allowed, string provider, string purpose, string mode, int originalChars, int transmittedChars, IReadOnlyList<SecretFinding> findings, int redactions, string reason, string payload, bool containsFileContext, bool containsMemoryContext, bool? minimized, string? correlationId = null)
    {
        var fingerprint = Convert.ToHexString(HMACSHA256.HashData(AuditHmacKey, Encoding.UTF8.GetBytes(payload)))[..16];
        var decision = new TransmissionDecision(allowed, provider, purpose, mode, originalChars, transmittedChars, findings, redactions, reason, fingerprint, containsFileContext, containsMemoryContext, minimized, correlationId);
        RecordBestEffort(decision);
        return decision;
    }

    private void RecordBestEffort(TransmissionDecision decision)
    {
        try
        {
            DecisionRecorded?.Invoke(this, decision);
        }
        // Decision observers are diagnostic only and must not suppress the audit record or privacy enforcement.
        catch (Exception)
        {
        }

        try
        {
            _auditSink?.Record(decision);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
