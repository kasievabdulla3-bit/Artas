using Artas.AI.Runtime;
using Artas.Core.Models;
using Artas.Core.Security;

namespace Artas.Presentation.ViewModels;

public static class OperatorRouteStateProjector
{
    public static OperatorRouteStateSnapshot Project(
        OperatorRouteRuntimeSnapshot? runtime,
        RuntimeReasoningSettingsSnapshot reasoningSettings,
        RuntimeModelSettingsSnapshot? modelSettings,
        string? privacyMode,
        bool sessionApiOnlyActive,
        bool reasoningProviderAvailable,
        bool? deepSeekCredentialAvailable = null)
    {
        ArgumentNullException.ThrowIfNull(reasoningSettings);
        runtime ??= OperatorRouteRuntimeSnapshot.Empty;
        var selectedProvider = !reasoningProviderAvailable
            ? OperatorReasoningProviderClass.None
            : sessionApiOnlyActive ? OperatorReasoningProviderClass.DeepSeekApi : OperatorReasoningProviderClass.Hybrid;
        var manualLocal = modelSettings is not null && (modelSettings.SelectionMode == "manual" || modelSettings.ModelPath.Length != 0);
        var selectedLocalClass = modelSettings is null
            ? OperatorLocalModelClass.Unavailable
            : manualLocal ? OperatorLocalModelClass.Manual : OperatorLocalModelClass.Automatic;
        var selectedLocalModelId = modelSettings is not null && manualLocal && !string.IsNullOrWhiteSpace(modelSettings.ModelPath)
            ? SafeText("local:" + Path.GetFileName(modelSettings.ModelPath), 160)
            : null;
        var selectedDeepSeekModelId = RuntimeReasoningSettings.IsValidDeepSeekModel(reasoningSettings.DeepSeekModel)
            ? SafeText(reasoningSettings.DeepSeekModel, 80)
            : null;
        var currentPrivacyMode = MapPrivacyMode(privacyMode);
        var outboundPrivacyMode = runtime.OutboundState == OperatorOutboundPrivacyStateKind.NotEvaluated
            ? OperatorPrivacyModeKind.Unknown
            : MapPrivacyMode(runtime.OutboundPrivacyMode);
        var detailsIncomplete = selectedProvider == OperatorReasoningProviderClass.Unknown
            || runtime.Route == OperatorEffectiveRouteKind.Unknown
            || (runtime.EffectiveProviderClass == OperatorReasoningProviderClass.Unknown && runtime.Route != OperatorEffectiveRouteKind.Evaluating)
            || currentPrivacyMode == OperatorPrivacyModeKind.Unknown
            || runtime.OutboundState == OperatorOutboundPrivacyStateKind.Unknown
            || (reasoningSettings.DeepSeekEnabled && deepSeekCredentialAvailable is null)
            || selectedDeepSeekModelId is null;
        return new OperatorRouteStateSnapshot(
            runtime.Route,
            runtime.ThinkingState,
            selectedProvider,
            runtime.EffectiveProviderClass,
            selectedLocalClass,
            selectedLocalModelId,
            selectedDeepSeekModelId,
            reasoningSettings.DeepSeekEnabled,
            deepSeekCredentialAvailable,
            SafeText(runtime.EffectiveModelId, 160),
            modelSettings?.FastModelEnabled ?? false,
            reasoningSettings.ThinkingEnabled,
            currentPrivacyMode,
            sessionApiOnlyActive,
            sessionApiOnlyActive ? OperatorSessionOverridePersistence.SessionOnly : OperatorSessionOverridePersistence.NotActive,
            runtime.OutboundState,
            runtime.OutboundRedactionCount,
            runtime.OutboundSecretFindingCount,
            runtime.OutboundMinimized,
            runtime.OutboundContainsFileContext,
            runtime.OutboundContainsMemoryContext,
            SafeText(runtime.OutboundProvider, 80),
            SafeText(runtime.OutboundPurpose, 120),
            outboundPrivacyMode,
            runtime.RouteEvaluatedAt,
            runtime.RouteEvaluationStartedAt,
            runtime.OutboundEvaluatedAt,
            SafeText(runtime.RouteErrorSummary, 300),
            detailsIncomplete);
    }

    private static OperatorPrivacyModeKind MapPrivacyMode(string? mode) => mode switch
    {
        "local_only" => OperatorPrivacyModeKind.LocalOnly,
        "privacy_first" => OperatorPrivacyModeKind.PrivacyFirst,
        "hybrid" => OperatorPrivacyModeKind.Hybrid,
        "custom" => OperatorPrivacyModeKind.Custom,
        _ => OperatorPrivacyModeKind.Unknown,
    };

    private static string? SafeText(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(text), maxChars);
    }
}
