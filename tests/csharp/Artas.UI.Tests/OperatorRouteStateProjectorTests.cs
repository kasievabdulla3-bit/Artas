using Artas.AI.Runtime;
using Artas.Core.Models;
using Artas.Presentation.ViewModels;
using Xunit;

namespace Artas.UI.Tests;

public sealed class OperatorRouteStateProjectorTests
{
    [Fact]
    public void InitialApiOnlyStateIsSessionOnlyAndDoesNotClaimCloudUse()
    {
        var reasoning = new RuntimeReasoningSettingsSnapshot(true, true, RuntimeReasoningSettings.DeepSeekReasonerModel);
        var model = new RuntimeModelSettingsSnapshot("manual", "/home/user/private-model.gguf", string.Empty, true);

        var snapshot = OperatorRouteStateProjector.Project(null, reasoning, model, "hybrid", sessionApiOnlyActive: true, reasoningProviderAvailable: true);

        Assert.Equal(OperatorEffectiveRouteKind.NotEvaluated, snapshot.EffectiveRoute);
        Assert.Equal(OperatorReasoningProviderClass.DeepSeekApi, snapshot.SelectedProviderClass);
        Assert.Equal(OperatorReasoningProviderClass.None, snapshot.EffectiveProviderClass);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekReasonerModel, snapshot.SelectedDeepSeekModelId);
        Assert.Equal("local:private-model.gguf", snapshot.SelectedLocalModelId);
        Assert.True(snapshot.SessionApiOnlyActive);
        Assert.Equal(OperatorSessionOverridePersistence.SessionOnly, snapshot.SessionApiOnlyPersistence);
        Assert.Equal(OperatorPrivacyModeKind.Hybrid, snapshot.PrivacyMode);
        Assert.Equal(OperatorOutboundPrivacyStateKind.NotEvaluated, snapshot.OutboundState);
        Assert.True(snapshot.ConfiguredLocalThinkingEnabled);
        Assert.True(snapshot.FastLocalLaneEnabled);
        Assert.True(snapshot.DeepSeekEnabled);
        Assert.Null(snapshot.DeepSeekCredentialAvailable);
    }

    [Fact]
    public void FallbackAndPrivacyOutcomeExposeActualRouteWithoutPayloads()
    {
        var runtime = OperatorRouteRuntimeSnapshot.Empty with
        {
            Route = OperatorEffectiveRouteKind.Fallback,
            ThinkingState = OperatorThinkingState.Disabled,
            EffectiveProviderClass = OperatorReasoningProviderClass.LocalModel,
            EffectiveModelId = "local:model.gguf",
            RouteEvaluatedAt = new DateTimeOffset(2026, 12, 22, 1, 2, 3, TimeSpan.Zero),
            OutboundState = OperatorOutboundPrivacyStateKind.AllowedAfterRedactionAndMinimization,
            OutboundRedactionCount = 2,
            OutboundSecretFindingCount = 3,
            OutboundMinimized = true,
            OutboundContainsFileContext = true,
            OutboundContainsMemoryContext = false,
            OutboundProvider = "deepseek",
            OutboundPurpose = "chat",
            OutboundPrivacyMode = "hybrid",
            OutboundEvaluatedAt = new DateTimeOffset(2026, 12, 22, 1, 2, 4, TimeSpan.Zero),
        };

        var snapshot = OperatorRouteStateProjector.Project(runtime, new RuntimeReasoningSettingsSnapshot(false, true, RuntimeReasoningSettings.DeepSeekChatModel), new RuntimeModelSettingsSnapshot("auto", string.Empty, string.Empty, true), "hybrid", false, true, deepSeekCredentialAvailable: false);

        Assert.Equal(OperatorEffectiveRouteKind.Fallback, snapshot.EffectiveRoute);
        Assert.Equal(OperatorReasoningProviderClass.LocalModel, snapshot.EffectiveProviderClass);
        Assert.Equal("local:model.gguf", snapshot.EffectiveModelId);
        Assert.Equal(OperatorThinkingState.Disabled, snapshot.ThinkingState);
        Assert.Equal(OperatorOutboundPrivacyStateKind.AllowedAfterRedactionAndMinimization, snapshot.OutboundState);
        Assert.Equal(2, snapshot.OutboundRedactionCount);
        Assert.True(snapshot.OutboundMinimized);
        Assert.True(snapshot.OutboundContainsFileContext);
        Assert.Equal(OperatorPrivacyModeKind.Hybrid, snapshot.OutboundPrivacyMode);
        Assert.False(snapshot.SessionApiOnlyActive);
        Assert.Equal(OperatorSessionOverridePersistence.NotActive, snapshot.SessionApiOnlyPersistence);
        var card = new OperatorRouteStateCardViewModel(snapshot);
        Assert.Equal("fallback", card.CompactText);
        Assert.True(card.IsRouteWarning);
        Assert.Equal("использована модель: local:model.gguf", card.ModelText);
        Assert.Contains("редактирования и минимизации", card.OutboundText);
        Assert.Contains("замен: 2", card.OutboundMetaText);
        Assert.Contains("секретов: 3", card.OutboundMetaText);
        Assert.Contains("файлы да", card.OutboundMetaText);
        Assert.Contains("память нет", card.OutboundMetaText);
    }

    [Fact]
    public void EvaluatingStateIsExplicitWithoutClaimingProviderOrIncompleteDetails()
    {
        var started = new DateTimeOffset(2026, 12, 22, 2, 3, 4, TimeSpan.Zero);
        var runtime = OperatorRouteRuntimeSnapshot.Empty with
        {
            Route = OperatorEffectiveRouteKind.Evaluating,
            EffectiveProviderClass = OperatorReasoningProviderClass.Unknown,
            RouteEvaluationStartedAt = started,
        };

        var snapshot = OperatorRouteStateProjector.Project(runtime, new RuntimeReasoningSettingsSnapshot(false, true, RuntimeReasoningSettings.DeepSeekChatModel), null, "hybrid", false, true, deepSeekCredentialAvailable: false);

        Assert.Equal(OperatorEffectiveRouteKind.Evaluating, snapshot.EffectiveRoute);
        Assert.Equal(started, snapshot.RouteEvaluationStartedAt);
        Assert.Null(snapshot.RouteEvaluatedAt);
        Assert.Equal(OperatorReasoningProviderClass.Unknown, snapshot.EffectiveProviderClass);
        Assert.False(snapshot.DetailsIncomplete);
    }

    [Fact]
    public void UnavailableAndUnknownStatesRemainExplicit()
    {
        var runtime = OperatorRouteRuntimeSnapshot.Empty with
        {
            Route = OperatorEffectiveRouteKind.Unknown,
            EffectiveProviderClass = OperatorReasoningProviderClass.Unknown,
            RouteErrorSummary = "unknown failure",
        };

        var snapshot = OperatorRouteStateProjector.Project(runtime, new RuntimeReasoningSettingsSnapshot(false, true, "unsupported-model"), null, "unexpected", false, false);

        Assert.Equal(OperatorReasoningProviderClass.None, snapshot.SelectedProviderClass);
        Assert.Equal(OperatorPrivacyModeKind.Unknown, snapshot.PrivacyMode);
        Assert.Equal(OperatorLocalModelClass.Unavailable, snapshot.SelectedLocalModelClass);
        Assert.Null(snapshot.SelectedDeepSeekModelId);
        Assert.True(snapshot.DetailsIncomplete);
        Assert.Equal("unknown failure", snapshot.RouteErrorSummary);
    }

    [Fact]
    public void HostileMetadataIsRedactedAndSingleLine()
    {
        const string secret = "sk-1111111111aaaaaaaaaaaaaaaa";
        var runtime = OperatorRouteRuntimeSnapshot.Empty with
        {
            Route = OperatorEffectiveRouteKind.Unavailable,
            EffectiveProviderClass = OperatorReasoningProviderClass.Unknown,
            RouteErrorSummary = "failed " + secret + "\nnext\u0007",
            EffectiveModelId = "model\n" + secret,
            OutboundProvider = "deepseek\n" + secret,
        };

        var snapshot = OperatorRouteStateProjector.Project(runtime, new RuntimeReasoningSettingsSnapshot(false, true, RuntimeReasoningSettings.DeepSeekChatModel), null, "local_only", false, true);

        Assert.DoesNotContain(secret, snapshot.RouteErrorSummary);
        Assert.DoesNotContain(secret, snapshot.EffectiveModelId);
        Assert.DoesNotContain(secret, snapshot.OutboundProvider);
        Assert.False(snapshot.RouteErrorSummary!.Any(char.IsControl));
        Assert.False(snapshot.EffectiveModelId!.Any(char.IsControl));
    }
}
