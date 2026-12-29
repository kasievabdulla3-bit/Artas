namespace Artas.Presentation.ViewModels;

public sealed record OperatorPrivacyAuditSnapshot(
    IReadOnlyList<OperatorPrivacyAuditEvent> Events,
    OperatorPrivacyAuditState State,
    bool Truncated,
    bool RetentionTruncated,
    int RetentionMarkerCount,
    bool HasMore,
    int InvalidLines,
    string? UnavailableReason)
{
    public static OperatorPrivacyAuditSnapshot Unavailable(string reason) =>
        new(Array.AsReadOnly(Array.Empty<OperatorPrivacyAuditEvent>()), OperatorPrivacyAuditState.Unavailable, false, false, 0, false, 0, reason);
}
