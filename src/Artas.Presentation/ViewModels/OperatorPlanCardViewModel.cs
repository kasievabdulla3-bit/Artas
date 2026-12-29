using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Artas.Presentation.ViewModels;

public sealed class OperatorPlanCardViewModel : ObservableObject
{
    private readonly string? _planId;
    private readonly string _objectiveIdentity;
    private readonly OperatorPlanPurpose _purposeIdentity;
    private OperatorPlanSnapshot _plan;

    public OperatorPlanCardViewModel(OperatorPlanSnapshot plan)
    {
        _plan = plan;
        _planId = plan.PlanId;
        _objectiveIdentity = plan.Objective;
        _purposeIdentity = plan.Purpose;
        Steps = [];
        Update(plan);
    }

    public string Objective => _plan.Objective;

    public string ExactTextFallback => _plan.ExactTextFallback;

    public string StatusText => StatusLabel(_plan.Status);

    public bool IsSuccess => _plan.Status == OperatorPlanStatus.Completed;

    public bool IsError => _plan.Status is OperatorPlanStatus.Failed or OperatorPlanStatus.VerificationFailed or OperatorPlanStatus.Blocked;

    public bool IsWarning => _plan.Status is OperatorPlanStatus.ApprovalRequired or OperatorPlanStatus.ConfirmationRequired or OperatorPlanStatus.Paused or OperatorPlanStatus.Cancelled;

    public bool IsInfo => _plan.Status == OperatorPlanStatus.Running;

    public string PurposeText => _plan.Purpose switch
    {
        OperatorPlanPurpose.Recovery => "восстановление",
        OperatorPlanPurpose.Restored => "восстановленный маршрут",
        _ => "исходный план",
    };

    public string ProgressText => _plan.CompletedStepCount + "/" + _plan.TotalStepCount;

    public double ProgressValue => _plan.TotalStepCount == 0 ? 0 : _plan.CompletedStepCount * 100.0 / _plan.TotalStepCount;

    public bool ShowProgress => _plan.TotalStepCount > 0;

    public string? TrustedRootText => _plan.TrustedRootPath is null ? null : "корень: " + _plan.TrustedRootPath;

    public bool HasTrustedRoot => TrustedRootText is not null;

    public string MetadataText
    {
        get
        {
            var metadata = new List<string>();
            if (_plan.IsRestored)
            {
                metadata.Add("восстановлен после перезапуска");
            }

            if (_plan.IsRedacted)
            {
                metadata.Add("секретоподобное скрыто");
            }

            if (_plan.IsTruncated)
            {
                metadata.Add("данные сокращены");
            }

            if (_plan.HasUnavailableFields)
            {
                metadata.Add("часть данных недоступна");
            }

            return string.Join(" · ", metadata);
        }
    }

    public bool HasMetadataText => !string.IsNullOrWhiteSpace(MetadataText);

    public string RiskText
    {
        get
        {
            var risks = new List<string>();
            if (_plan.PartialMutationPossible)
            {
                risks.Add("частичные изменения возможны");
            }

            if (_plan.IrreversibleActionsPossible)
            {
                risks.Add("необратимые действия возможны");
            }

            if (_plan.RiskAssessmentUncertain)
            {
                risks.Add("оценка риска неполная");
            }

            return string.Join(" · ", risks);
        }
    }

    public bool HasRiskText => !string.IsNullOrWhiteSpace(RiskText);

    public string? VerificationSummary => _plan.VerificationSummary;

    public bool HasVerificationSummary => !string.IsNullOrWhiteSpace(_plan.VerificationSummary);

    public string? ErrorText => string.IsNullOrWhiteSpace(_plan.ErrorSummary) ? null : "ошибка: " + _plan.ErrorSummary;

    public bool HasErrorText => ErrorText is not null;

    public string? RecoveryText => string.IsNullOrWhiteSpace(_plan.RecoverySummary) ? null : "восстановление: " + _plan.RecoverySummary;

    public bool HasRecoveryText => RecoveryText is not null;

    public ObservableCollection<OperatorPlanStepItemViewModel> Steps { get; }

    public bool MatchesIdentity(OperatorPlanSnapshot plan) =>
        string.Equals(_planId, plan.PlanId, StringComparison.Ordinal)
        && string.Equals(_objectiveIdentity, plan.Objective, StringComparison.Ordinal)
        && _purposeIdentity == plan.Purpose;

    public void Update(OperatorPlanSnapshot plan)
    {
        _plan = plan;
        UpdateSteps(plan);
        OnPropertyChanged(nameof(Objective));
        OnPropertyChanged(nameof(ExactTextFallback));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsSuccess));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(IsInfo));
        OnPropertyChanged(nameof(PurposeText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ProgressValue));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(TrustedRootText));
        OnPropertyChanged(nameof(HasTrustedRoot));
        OnPropertyChanged(nameof(MetadataText));
        OnPropertyChanged(nameof(HasMetadataText));
        OnPropertyChanged(nameof(RiskText));
        OnPropertyChanged(nameof(HasRiskText));
        OnPropertyChanged(nameof(VerificationSummary));
        OnPropertyChanged(nameof(HasVerificationSummary));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasErrorText));
        OnPropertyChanged(nameof(RecoveryText));
        OnPropertyChanged(nameof(HasRecoveryText));
    }

    private void UpdateSteps(OperatorPlanSnapshot plan)
    {
        for (var index = 0; index < plan.Steps.Count; index++)
        {
            var step = plan.Steps[index];
            var isCurrent = plan.CurrentStepIndex == step.Index;
            if (index < Steps.Count && Steps[index].MatchesIdentity(step))
            {
                Steps[index].Update(step, isCurrent);
            }
            else if (index < Steps.Count)
            {
                Steps[index] = new OperatorPlanStepItemViewModel(step, isCurrent);
            }
            else
            {
                Steps.Add(new OperatorPlanStepItemViewModel(step, isCurrent));
            }
        }

        while (Steps.Count > plan.Steps.Count)
        {
            Steps.RemoveAt(Steps.Count - 1);
        }
    }

    private static string StatusLabel(OperatorPlanStatus status) => status switch
    {
        OperatorPlanStatus.ApprovalRequired => "нужно подтверждение",
        OperatorPlanStatus.Running => "выполняется",
        OperatorPlanStatus.ConfirmationRequired => "нужно подтверждение шага",
        OperatorPlanStatus.Paused => "на паузе",
        OperatorPlanStatus.Completed => "завершён",
        OperatorPlanStatus.Failed => "ошибка",
        OperatorPlanStatus.VerificationFailed => "проверка не пройдена",
        OperatorPlanStatus.Blocked => "заблокирован",
        OperatorPlanStatus.Cancelled => "отменён",
        _ => "состояние неизвестно",
    };
}
