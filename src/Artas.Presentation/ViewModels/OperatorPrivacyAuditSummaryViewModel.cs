namespace Artas.Presentation.ViewModels;

public sealed class OperatorPrivacyAuditSummaryViewModel
{
    public OperatorPrivacyAuditSummaryViewModel(OperatorPrivacyAuditSnapshot snapshot)
    {
        State = snapshot.State;
        IsAvailable = snapshot.State == OperatorPrivacyAuditState.Available;
        IsEmpty = snapshot.State == OperatorPrivacyAuditState.Empty;
        IsDegraded = snapshot.State == OperatorPrivacyAuditState.Degraded;
        IsUnavailable = snapshot.State == OperatorPrivacyAuditState.Unavailable;
        ShowStateCard = !IsAvailable;
        IsInfo = IsEmpty;
        IsWarning = IsDegraded;
        IsError = IsUnavailable;
        StateText = snapshot.State switch
        {
            OperatorPrivacyAuditState.Empty => "пусто",
            OperatorPrivacyAuditState.Degraded => "частично",
            OperatorPrivacyAuditState.Unavailable => "недоступен",
            _ => "доступен",
        };
        StateTitle = snapshot.State switch
        {
            OperatorPrivacyAuditState.Empty => "Внешних запросов ещё не было",
            OperatorPrivacyAuditState.Degraded => "Privacy-журнал показан частично",
            OperatorPrivacyAuditState.Unavailable => "Privacy-журнал недоступен",
            _ => "Privacy-журнал доступен",
        };
        StateDetail = snapshot.State switch
        {
            OperatorPrivacyAuditState.Empty => "Здесь появятся решения privacy gateway без содержимого prompt, файлов и поисковых запросов.",
            OperatorPrivacyAuditState.Degraded => DegradedDetail(snapshot),
            OperatorPrivacyAuditState.Unavailable => snapshot.UnavailableReason ?? "Причина недоступности неизвестна.",
            _ => string.Empty,
        };
    }

    public OperatorPrivacyAuditState State { get; }

    public bool IsAvailable { get; }

    public bool IsEmpty { get; }

    public bool IsDegraded { get; }

    public bool IsUnavailable { get; }

    public bool ShowStateCard { get; }

    public bool IsInfo { get; }

    public bool IsWarning { get; }

    public bool IsError { get; }

    public string StateText { get; }

    public string StateTitle { get; }

    public string StateDetail { get; }

    private static string DegradedDetail(OperatorPrivacyAuditSnapshot snapshot)
    {
        var parts = new List<string>();
        if (snapshot.Truncated)
        {
            parts.Add("файл превышает лимит, показаны последние строки");
        }

        if (snapshot.RetentionTruncated)
        {
            parts.Add("старые записи удалены retention-политикой" + (snapshot.RetentionMarkerCount > 1 ? " неоднократно" : string.Empty));
        }

        if (snapshot.InvalidLines > 0)
        {
            parts.Add("повреждённых строк пропущено: " + snapshot.InvalidLines);
        }

        return parts.Count == 0
            ? "Часть данных журнала недоступна."
            : string.Join("; ", parts) + ".";
    }
}
