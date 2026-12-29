namespace Artas.Core.Privacy;

public sealed record PrivacyAuditEvent(
    DateTimeOffset Timestamp,
    bool Allowed,
    string Provider,
    string Purpose,
    string Mode,
    int OriginalChars,
    int TransmittedChars,
    IReadOnlyList<SecretFinding> Findings,
    int Redactions,
    string Reason,
    string PayloadFingerprint,
    bool? ContainsFileContext = null,
    bool? ContainsMemoryContext = null,
    bool? Minimized = null,
    string? CorrelationId = null);
