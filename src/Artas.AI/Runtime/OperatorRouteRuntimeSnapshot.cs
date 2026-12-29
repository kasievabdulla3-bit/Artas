using Artas.Core.Models;

namespace Artas.AI.Runtime;

public sealed record OperatorRouteRuntimeSnapshot(
    OperatorEffectiveRouteKind Route,
    OperatorThinkingState ThinkingState,
    OperatorReasoningProviderClass EffectiveProviderClass,
    string? EffectiveModelId,
    string? RouteErrorSummary,
    DateTimeOffset? RouteEvaluatedAt,
    DateTimeOffset? RouteEvaluationStartedAt,
    OperatorOutboundPrivacyStateKind OutboundState,
    int? OutboundRedactionCount,
    int? OutboundSecretFindingCount,
    bool? OutboundMinimized,
    bool? OutboundContainsFileContext,
    bool? OutboundContainsMemoryContext,
    string? OutboundProvider,
    string? OutboundPurpose,
    string? OutboundPrivacyMode,
    DateTimeOffset? OutboundEvaluatedAt)
{
    public static OperatorRouteRuntimeSnapshot Empty { get; } = new(
        OperatorEffectiveRouteKind.NotEvaluated,
        OperatorThinkingState.Unknown,
        OperatorReasoningProviderClass.None,
        null,
        null,
        null,
        null,
        OperatorOutboundPrivacyStateKind.NotEvaluated,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null,
        null);
}
