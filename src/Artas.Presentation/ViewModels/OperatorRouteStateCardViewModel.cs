using Artas.Core.Models;

namespace Artas.Presentation.ViewModels;

public sealed class OperatorRouteStateCardViewModel
{
    public OperatorRouteStateCardViewModel(OperatorRouteStateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        CompactText = state.EffectiveRoute switch
        {
            OperatorEffectiveRouteKind.NotEvaluated => "не оценён",
            OperatorEffectiveRouteKind.Evaluating => "оценка…",
            OperatorEffectiveRouteKind.Local => "локально",
            OperatorEffectiveRouteKind.Api => "API",
            OperatorEffectiveRouteKind.Fallback => "fallback",
            OperatorEffectiveRouteKind.Blocked => "блокирован",
            OperatorEffectiveRouteKind.Unavailable => "недоступен",
            _ => "неизвестно",
        };
        RouteText = state.EffectiveRoute switch
        {
            OperatorEffectiveRouteKind.NotEvaluated => "ещё не оценён; использование не подтверждено",
            OperatorEffectiveRouteKind.Evaluating => "оценивается; результат ещё не подтверждён",
            OperatorEffectiveRouteKind.Local => "использован локальный маршрут",
            OperatorEffectiveRouteKind.Api => "использован API-маршрут",
            OperatorEffectiveRouteKind.Fallback => "использован fallback-маршрут после неудачи первого выбора",
            OperatorEffectiveRouteKind.Blocked => "внешний маршрут заблокирован privacy gateway",
            OperatorEffectiveRouteKind.Unavailable => "ни один настроенный маршрут не завершился",
            _ => "фактический маршрут неизвестен",
        };
        IsRouteSuccess = state.EffectiveRoute == OperatorEffectiveRouteKind.Local;
        IsRouteWarning = state.EffectiveRoute is OperatorEffectiveRouteKind.Fallback or OperatorEffectiveRouteKind.Blocked or OperatorEffectiveRouteKind.Unknown;
        IsRouteError = state.EffectiveRoute == OperatorEffectiveRouteKind.Unavailable;
        IsRouteInfo = !IsRouteSuccess && !IsRouteWarning && !IsRouteError;

        ProviderText = "настроено: " + SelectedProviderLabel(state.SelectedProviderClass)
            + " · использовано: " + EffectiveProviderLabel(state.EffectiveProviderClass, state.EffectiveRoute);
        ModelText = BuildModelText(state);
        ThinkingText = state.ThinkingState switch
        {
            OperatorThinkingState.Enabled => "мышление локального маршрута: включено",
            OperatorThinkingState.Disabled => "мышление локального маршрута: выключено",
            OperatorThinkingState.NotApplicable => "не применимо для API-маршрута",
            _ => "пока неизвестно · настройка: " + (state.ConfiguredLocalThinkingEnabled ? "включено" : "выключено"),
        };
        PrivacyText = "эффективный режим: " + PrivacyModeLabel(state.PrivacyMode);
        SessionText = BuildSessionText(state);
        OutboundText = state.OutboundState switch
        {
            OperatorOutboundPrivacyStateKind.NotEvaluated => "передача ещё не оценивалась",
            OperatorOutboundPrivacyStateKind.Allowed => "передача разрешена",
            OperatorOutboundPrivacyStateKind.AllowedAfterRedaction => "разрешена после редактирования",
            OperatorOutboundPrivacyStateKind.AllowedWithMinimization => "разрешена после минимизации",
            OperatorOutboundPrivacyStateKind.AllowedAfterRedactionAndMinimization => "разрешена после редактирования и минимизации",
            OperatorOutboundPrivacyStateKind.Blocked => "передача заблокирована",
            _ => "решение privacy gateway неизвестно",
        };
        IsOutboundSuccess = state.OutboundState is OperatorOutboundPrivacyStateKind.Allowed
            or OperatorOutboundPrivacyStateKind.AllowedAfterRedaction
            or OperatorOutboundPrivacyStateKind.AllowedWithMinimization
            or OperatorOutboundPrivacyStateKind.AllowedAfterRedactionAndMinimization;
        IsOutboundWarning = state.OutboundState is OperatorOutboundPrivacyStateKind.Blocked or OperatorOutboundPrivacyStateKind.Unknown;
        IsOutboundInfo = !IsOutboundSuccess && !IsOutboundWarning;
        OutboundMetaText = BuildOutboundMetaText(state);
        HasOutboundMetaText = OutboundMetaText.Length != 0;
        TimeText = BuildTimeText(state);
        HasTimeText = TimeText.Length != 0;
        RouteErrorText = state.RouteErrorSummary ?? string.Empty;
        HasRouteErrorText = RouteErrorText.Length != 0;
        DetailsIncompleteText = state.DetailsIncomplete
            ? "Часть данных маршрута или приватности недоступна; неизвестное не считается безопасным."
            : string.Empty;
        HasDetailsIncompleteText = DetailsIncompleteText.Length != 0;
        CompactTooltip = RouteText + "\n" + ProviderText + "\n" + PrivacyText + "\n" + OutboundText;
    }

    public string CompactText { get; }

    public string CompactTooltip { get; }

    public string RouteText { get; }

    public bool IsRouteSuccess { get; }

    public bool IsRouteWarning { get; }

    public bool IsRouteError { get; }

    public bool IsRouteInfo { get; }

    public string ProviderText { get; }

    public string ModelText { get; }

    public string ThinkingText { get; }

    public string PrivacyText { get; }

    public string SessionText { get; }

    public string OutboundText { get; }

    public bool IsOutboundSuccess { get; }

    public bool IsOutboundWarning { get; }

    public bool IsOutboundInfo { get; }

    public string OutboundMetaText { get; }

    public bool HasOutboundMetaText { get; }

    public string TimeText { get; }

    public bool HasTimeText { get; }

    public string RouteErrorText { get; }

    public bool HasRouteErrorText { get; }

    public string DetailsIncompleteText { get; }

    public bool HasDetailsIncompleteText { get; }

    private static string SelectedProviderLabel(OperatorReasoningProviderClass providerClass) => providerClass switch
    {
        OperatorReasoningProviderClass.Hybrid => "гибрид",
        OperatorReasoningProviderClass.DeepSeekApi => "только API на этот запуск",
        OperatorReasoningProviderClass.LocalModel => "локальная модель",
        OperatorReasoningProviderClass.None => "нет провайдера",
        _ => "неизвестно",
    };

    private static string EffectiveProviderLabel(OperatorReasoningProviderClass providerClass, OperatorEffectiveRouteKind route)
    {
        if (route == OperatorEffectiveRouteKind.NotEvaluated && providerClass == OperatorReasoningProviderClass.None)
        {
            return "пока нет";
        }

        return providerClass switch
        {
            OperatorReasoningProviderClass.Hybrid => "гибрид",
            OperatorReasoningProviderClass.DeepSeekApi => "DeepSeek API",
            OperatorReasoningProviderClass.LocalModel => "локальная модель",
            OperatorReasoningProviderClass.None => "нет",
            _ => "неизвестно",
        };
    }

    private static string BuildModelText(OperatorRouteStateSnapshot state)
    {
        if (!string.IsNullOrWhiteSpace(state.EffectiveModelId))
        {
            return "использована модель: " + state.EffectiveModelId;
        }

        return "фактическая модель пока неизвестна";
    }

    private static string PrivacyModeLabel(OperatorPrivacyModeKind privacyMode) => privacyMode switch
    {
        OperatorPrivacyModeKind.LocalOnly => "только локально",
        OperatorPrivacyModeKind.PrivacyFirst => "сначала приватность",
        OperatorPrivacyModeKind.Hybrid => "гибрид",
        OperatorPrivacyModeKind.Custom => "настраиваемые правила",
        _ => "неизвестен",
    };

    private static string BuildSessionText(OperatorRouteStateSnapshot state)
    {
        if (!state.SessionApiOnlyActive)
        {
            return "API-only не активен";
        }

        return state.SessionApiOnlyPersistence switch
        {
            OperatorSessionOverridePersistence.SessionOnly => "API-only активен только в этом запуске",
            OperatorSessionOverridePersistence.Persistent => "API-only активен и сохраняется",
            OperatorSessionOverridePersistence.NotActive => "API-only активен; состояние сохранения противоречиво",
            _ => "API-only активен; сохраняемость неизвестна",
        };
    }

    private static string BuildOutboundMetaText(OperatorRouteStateSnapshot state)
    {
        if (state.OutboundState == OperatorOutboundPrivacyStateKind.NotEvaluated)
        {
            return string.Empty;
        }

        var parts = new List<string>(8);
        if (!string.IsNullOrWhiteSpace(state.OutboundProvider))
        {
            parts.Add(state.OutboundProvider);
        }

        if (!string.IsNullOrWhiteSpace(state.OutboundPurpose))
        {
            parts.Add("цель " + state.OutboundPurpose);
        }

        if (state.OutboundPrivacyMode != OperatorPrivacyModeKind.Unknown)
        {
            parts.Add("режим " + PrivacyModeLabel(state.OutboundPrivacyMode));
        }

        if (state.OutboundRedactionCount is not null)
        {
            parts.Add("замен: " + state.OutboundRedactionCount.Value);
        }

        if (state.OutboundSecretFindingCount is not null)
        {
            parts.Add("секретов: " + state.OutboundSecretFindingCount.Value);
        }

        parts.Add("минимизация " + NullableTruth(state.OutboundMinimized));
        parts.Add("файлы " + NullableTruth(state.OutboundContainsFileContext));
        parts.Add("память " + NullableTruth(state.OutboundContainsMemoryContext));
        return string.Join(" · ", parts);
    }

    private static string NullableTruth(bool? value) => value switch
    {
        true => "да",
        false => "нет",
        _ => "неизвестно",
    };

    private static string BuildTimeText(OperatorRouteStateSnapshot state)
    {
        var parts = new List<string>(2);
        if (state.RouteEvaluationStartedAt is not null)
        {
            parts.Add("оценка началась " + FormatTime(state.RouteEvaluationStartedAt.Value));
        }
        else if (state.RouteEvaluatedAt is not null)
        {
            parts.Add("маршрут оценён " + FormatTime(state.RouteEvaluatedAt.Value));
        }

        if (state.OutboundEvaluatedAt is not null)
        {
            parts.Add("передача оценена " + FormatTime(state.OutboundEvaluatedAt.Value));
        }

        return string.Join(" · ", parts);
    }

    private static string FormatTime(DateTimeOffset value) => value.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}
