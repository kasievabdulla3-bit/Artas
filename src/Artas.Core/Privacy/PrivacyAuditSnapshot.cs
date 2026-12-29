namespace Artas.Core.Privacy;

public sealed record PrivacyAuditSnapshot(IReadOnlyList<PrivacyAuditEvent> Events, int InvalidLines, bool ReadError, bool Truncated = false, bool RetentionTruncated = false, int RetentionMarkerCount = 0);
