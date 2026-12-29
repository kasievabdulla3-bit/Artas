namespace Artas.Core.Models;

public enum OperatorEffectiveRouteKind
{
    Unknown,
    NotEvaluated,
    Evaluating,
    Local,
    Api,
    Fallback,
    Blocked,
    Unavailable,
}
