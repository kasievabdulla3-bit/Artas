namespace Artas.Core.Models;

public enum OperatorOutboundPrivacyStateKind
{
    Unknown,
    NotEvaluated,
    Allowed,
    AllowedAfterRedaction,
    AllowedWithMinimization,
    AllowedAfterRedactionAndMinimization,
    Blocked,
}
