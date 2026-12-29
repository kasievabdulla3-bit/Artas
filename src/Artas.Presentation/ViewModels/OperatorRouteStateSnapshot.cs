using Artas.Core.Models;

namespace Artas.Presentation.ViewModels;

public sealed record OperatorRouteStateSnapshot(
    OperatorEffectiveRouteKind EffectiveRoute,
    OperatorThinkingState ThinkingState,
    OperatorReasoningProviderClass SelectedProviderClass,
    OperatorReasoningProviderClass EffectiveProviderClass,
    OperatorLocalModelClass SelectedLocalModelClass,
    string? SelectedLocalModelId,
    string? SelectedDeepSeekModelId,
    bool DeepSeekEnabled,
    bool? DeepSeekCredentialAvailable,
    string? EffectiveModelId,
    bool FastLocalLaneEnabled,
    bool ConfiguredLocalThinkingEnabled,
    OperatorPrivacyModeKind PrivacyMode,
    bool SessionApiOnlyActive,
    OperatorSessionOverridePersistence SessionApiOnlyPersistence,
    OperatorOutboundPrivacyStateKind OutboundState,
    int? OutboundRedactionCount,
    int? OutboundSecretFindingCount,
    bool? OutboundMinimized,
    bool? OutboundContainsFileContext,
    bool? OutboundContainsMemoryContext,
    string? OutboundProvider,
    string? OutboundPurpose,
    OperatorPrivacyModeKind OutboundPrivacyMode,
    DateTimeOffset? RouteEvaluatedAt,
    DateTimeOffset? RouteEvaluationStartedAt,
    DateTimeOffset? OutboundEvaluatedAt,
    string? RouteErrorSummary,
    bool DetailsIncomplete);
