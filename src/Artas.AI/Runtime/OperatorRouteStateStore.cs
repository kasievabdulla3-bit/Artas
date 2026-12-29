using Artas.AI.Contracts;
using Artas.Core.Errors;
using Artas.Core.Models;
using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.AI.Runtime;

public sealed class OperatorRouteStateStore
{
    private readonly object _gate = new();
    private OperatorRouteRuntimeSnapshot _snapshot = OperatorRouteRuntimeSnapshot.Empty;

    public event EventHandler? Changed;

    public OperatorRouteRuntimeSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public void Attach(PrivacyGateway gateway)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        gateway.DecisionRecorded += (_, decision) => RecordPrivacyDecision(decision);
    }

    public void RecordEvaluationStarted() => UpdateSafely(snapshot => snapshot with
    {
        Route = OperatorEffectiveRouteKind.Evaluating,
        ThinkingState = OperatorThinkingState.Unknown,
        EffectiveProviderClass = OperatorReasoningProviderClass.Unknown,
        EffectiveModelId = null,
        RouteErrorSummary = null,
        RouteEvaluatedAt = null,
        RouteEvaluationStartedAt = DateTimeOffset.UtcNow,
    });

    public void RecordSuccess(ReasoningResponse response, bool usedFallback, bool thinkingEnabled)
    {
        if (response is null)
        {
            return;
        }

        var provider = response.UsedExternalProvider ? OperatorReasoningProviderClass.DeepSeekApi : OperatorReasoningProviderClass.LocalModel;
        var route = usedFallback
            ? OperatorEffectiveRouteKind.Fallback
            : response.UsedExternalProvider ? OperatorEffectiveRouteKind.Api : OperatorEffectiveRouteKind.Local;
        var thinking = provider == OperatorReasoningProviderClass.LocalModel
            ? thinkingEnabled ? OperatorThinkingState.Enabled : OperatorThinkingState.Disabled
            : OperatorThinkingState.NotApplicable;
        UpdateSafely(snapshot => snapshot with
        {
            Route = route,
            ThinkingState = thinking,
            EffectiveProviderClass = provider,
            EffectiveModelId = SafeText(response.ModelId, 160),
            RouteErrorSummary = null,
            RouteEvaluatedAt = DateTimeOffset.UtcNow,
            RouteEvaluationStartedAt = null,
        });
    }

    public void RecordFailure(OperatorEffectiveRouteKind route, ArtasException error)
    {
        if (error is null)
        {
            return;
        }

        UpdateSafely(snapshot => snapshot with
        {
            Route = route is OperatorEffectiveRouteKind.Blocked or OperatorEffectiveRouteKind.Unavailable ? route : OperatorEffectiveRouteKind.Unknown,
            ThinkingState = OperatorThinkingState.Unknown,
            EffectiveProviderClass = OperatorReasoningProviderClass.Unknown,
            EffectiveModelId = null,
            RouteErrorSummary = SafeText(error.UserMessage, 300),
            RouteEvaluatedAt = DateTimeOffset.UtcNow,
            RouteEvaluationStartedAt = null,
        });
    }

    public void RecordPrivacyDecision(TransmissionDecision decision)
    {
        if (decision is null)
        {
            return;
        }

        var outboundState = !decision.Allowed
            ? OperatorOutboundPrivacyStateKind.Blocked
            : decision.Redactions != 0 && decision.Minimized == true
                ? OperatorOutboundPrivacyStateKind.AllowedAfterRedactionAndMinimization
                : decision.Redactions != 0
                    ? OperatorOutboundPrivacyStateKind.AllowedAfterRedaction
                    : decision.Minimized == true
                        ? OperatorOutboundPrivacyStateKind.AllowedWithMinimization
                        : OperatorOutboundPrivacyStateKind.Allowed;
        UpdateSafely(snapshot => snapshot with
        {
            OutboundState = outboundState,
            OutboundRedactionCount = decision.Redactions,
            OutboundSecretFindingCount = decision.Findings.Sum(finding => finding.Count),
            OutboundMinimized = decision.Minimized,
            OutboundContainsFileContext = decision.ContainsFileContext,
            OutboundContainsMemoryContext = decision.ContainsMemoryContext,
            OutboundProvider = SafeText(decision.Provider, 80),
            OutboundPurpose = SafeText(decision.Purpose, 120),
            OutboundPrivacyMode = SafeText(decision.Mode, 80),
            OutboundEvaluatedAt = DateTimeOffset.UtcNow,
        });
    }

    private void UpdateSafely(Func<OperatorRouteRuntimeSnapshot, OperatorRouteRuntimeSnapshot> update)
    {
        try
        {
            lock (_gate)
            {
                _snapshot = update(_snapshot);
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
        // Route observation must never change reasoning or privacy enforcement behavior.
        catch (Exception)
        {
        }
    }

    private static string? SafeText(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(text), maxChars);
    }
}
