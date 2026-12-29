using Artas.AI.Contracts;
using Artas.Core.Errors;
using Artas.AI.Runtime;
using Artas.Core.Models;
using Artas.Core.Privacy;

namespace Artas.Execution.Reasoning;

public sealed class HybridReasoningProvider(IReasoningProvider localProvider, IReasoningProvider apiProvider, PrivacyGateway? privacyGateway = null, RuntimeReasoningSettings? runtimeReasoningSettings = null, OperatorRouteStateStore? routeStateStore = null) : IReasoningProvider
{
    public ReasoningMode Mode => ReasoningMode.FastLocal;

    public async Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        routeStateStore?.RecordEvaluationStarted();
        try
        {
            if (runtimeReasoningSettings?.ApiOnlyEnabled == true)
            {
                return await CompleteApiFirstAsync(request with { PreferredMode = ReasoningMode.Api, LocalFallbackAllowed = false }, cancellationToken).ConfigureAwait(false);
            }

            if (request.PreferredMode is ReasoningMode.FastLocal or ReasoningMode.StrongLocal)
            {
                return await CompleteLocalFirstAsync(request, cancellationToken).ConfigureAwait(false);
            }

            return await CompleteApiFirstAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error)
        {
            routeStateStore?.RecordFailure(
                OperatorEffectiveRouteKind.Unknown,
                new ArtasException(ArtasErrorCode.OperationCancelled, "Запрос мышления был отменён до получения результата маршрута.", innerException: error));
            throw;
        }
        catch (Exception error) when (error is not ArtasException)
        {
            routeStateStore?.RecordFailure(
                OperatorEffectiveRouteKind.Unknown,
                new ArtasException(ArtasErrorCode.Unknown, "Маршрут мышления завершился непредвиденной ошибкой до получения результата.", innerException: error));
            throw;
        }
    }

    private async Task<ReasoningResponse> CompleteLocalFirstAsync(ReasoningRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await localProvider.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            routeStateStore?.RecordSuccess(response, usedFallback: false, request.ThinkingEnabled);
            return response;
        }
        catch (ArtasException localError)
        {
            if (CloudForbidden() || !request.CloudFallbackAllowed)
            {
                routeStateStore?.RecordFailure(OperatorEffectiveRouteKind.Unavailable, localError);
                throw;
            }

            try
            {
                var response = await apiProvider.CompleteAsync(request with { PreferredMode = ReasoningMode.Api }, cancellationToken).ConfigureAwait(false);
                routeStateStore?.RecordSuccess(response, usedFallback: true, request.ThinkingEnabled);
                return response;
            }
            catch (ArtasException apiError)
            {
                var failure = new ArtasException(
                    ArtasErrorCode.CapabilityUnavailable,
                    "Локальная модель недоступна, а fallback во внешний API тоже не выполнен. Локально: " + Brief(localError.UserMessage) + " Внешний API: " + Brief(apiError.UserMessage),
                    technicalDetails: null,
                    innerException: apiError);
                routeStateStore?.RecordFailure(apiError.Code == ArtasErrorCode.PrivacyBlocked ? OperatorEffectiveRouteKind.Blocked : OperatorEffectiveRouteKind.Unavailable, failure);
                throw failure;
            }
        }
    }

    private async Task<ReasoningResponse> CompleteApiFirstAsync(ReasoningRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await apiProvider.CompleteAsync(request with { PreferredMode = ReasoningMode.Api }, cancellationToken).ConfigureAwait(false);
            routeStateStore?.RecordSuccess(response, usedFallback: false, request.ThinkingEnabled);
            return response;
        }
        catch (ArtasException apiError)
        {
            if (!request.LocalFallbackAllowed)
            {
                routeStateStore?.RecordFailure(apiError.Code == ArtasErrorCode.PrivacyBlocked ? OperatorEffectiveRouteKind.Blocked : OperatorEffectiveRouteKind.Unavailable, apiError);
                throw;
            }

            try
            {
                var response = await localProvider.CompleteAsync(request with { PreferredMode = ReasoningMode.StrongLocal }, cancellationToken).ConfigureAwait(false);
                routeStateStore?.RecordSuccess(response, usedFallback: true, request.ThinkingEnabled);
                return response;
            }
            catch (ArtasException localError)
            {
                var failure = new ArtasException(
                    ArtasErrorCode.CapabilityUnavailable,
                    "Внешний API недоступен, а локальный fallback тоже не выполнен. Внешний API: " + Brief(apiError.UserMessage) + " Локально: " + Brief(localError.UserMessage),
                    technicalDetails: null,
                    innerException: localError);
                routeStateStore?.RecordFailure(apiError.Code == ArtasErrorCode.PrivacyBlocked || localError.Code == ArtasErrorCode.PrivacyBlocked ? OperatorEffectiveRouteKind.Blocked : OperatorEffectiveRouteKind.Unavailable, failure);
                throw failure;
            }
        }
    }

    private bool CloudForbidden() =>
        privacyGateway?.Mode == "local_only" || (privacyGateway?.Mode == "custom" && !privacyGateway.CustomRules.AllowCloud);

    private static string Brief(string message)
    {
        var flattened = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return flattened.Length <= 180 ? flattened : flattened[..180] + "…";
    }
}
