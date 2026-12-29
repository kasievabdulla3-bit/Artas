using Artas.Core.Tools;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Artas.Presentation.ViewModels;

public sealed class OperatorPlanStepItemViewModel : ObservableObject
{
    private readonly int _indexIdentity;
    private readonly int _displayNumberIdentity;
    private readonly string _instructionIdentity;
    private readonly string? _toolIdentity;
    private OperatorPlanStepSnapshot _step;
    private bool _isCurrent;

    public OperatorPlanStepItemViewModel(OperatorPlanStepSnapshot step, bool isCurrent)
    {
        _step = step;
        _isCurrent = isCurrent;
        _indexIdentity = step.Index;
        _displayNumberIdentity = step.DisplayNumber;
        _instructionIdentity = step.Instruction;
        _toolIdentity = step.Tool;
    }

    public string DisplayNumberText => _step.DisplayNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string Instruction => _step.Instruction;

    public string StatusText => StatusLabel(_step.Status);

    public bool IsCurrent => _isCurrent;

    public bool IsSuccess => _step.Status == OperatorPlanStepStatus.Completed;

    public bool IsError => _step.Status is OperatorPlanStepStatus.Failed or OperatorPlanStepStatus.VerificationFailed or OperatorPlanStepStatus.Blocked;

    public bool IsWarning => _step.Status is OperatorPlanStepStatus.Paused or OperatorPlanStepStatus.Cancelled or OperatorPlanStepStatus.ConfirmationRequired;

    public bool IsInfo => _step.Status is OperatorPlanStepStatus.Running or OperatorPlanStepStatus.Verifying;

    public bool IsNeutral => !IsSuccess && !IsError && !IsWarning && !IsInfo;

    public string ToolText => string.IsNullOrWhiteSpace(_step.Tool) ? "инструмент не указан" : _step.Tool;

    public string DependencyText => _step.DependsOn.Count == 0
        ? "зависимостей нет"
        : "зависит от " + string.Join(", ", _step.DependsOn.Select(index => index.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public string ToolMetaText
    {
        get
        {
            var toolParts = new List<string> { ToolText, DependencyText };
            if (_step.RiskLevel is not null)
            {
                toolParts.Add(RiskLabel(_step.RiskLevel.Value));
            }

            if (_step.TouchesFiles == true)
            {
                toolParts.Add("файлы");
            }

            if (_step.UsesNetwork == true)
            {
                toolParts.Add("сеть");
            }

            if (_step.CanInjectInput == true)
            {
                toolParts.Add("ввод");
            }

            if (_step.DurationMs > 0)
            {
                toolParts.Add(_step.DurationMs.Value < 1000
                    ? _step.DurationMs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + " мс"
                    : (_step.DurationMs.Value / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " с");
            }

            return string.Join(" · ", toolParts);
        }
    }

    public string ArgumentSummary => _step.ArgumentSummary;

    public bool HasArgumentSummary => !string.IsNullOrWhiteSpace(_step.ArgumentSummary);

    public string? VerificationSummary => _step.VerificationSummary;

    public bool HasVerificationSummary => !string.IsNullOrWhiteSpace(_step.VerificationSummary);

    public string DetailsText
    {
        get
        {
            var details = new List<string>();
            if (HasArgumentSummary)
            {
                details.Add(_step.ArgumentSummary);
            }

            if (HasVerificationSummary)
            {
                details.Add(_step.VerificationSummary!);
            }

            return string.Join(" · ", details);
        }
    }

    public bool HasDetailsText => !string.IsNullOrWhiteSpace(DetailsText);

    public string? MessageSummary => _step.MessageSummary;

    public bool HasMessageSummary => !string.IsNullOrWhiteSpace(_step.MessageSummary)
        && (_step.Status != OperatorPlanStepStatus.Completed || !HasVerificationSummary);

    public string TruthFlagsText
    {
        get
        {
            var flags = new List<string>();
            if (_step.IsRedacted)
            {
                flags.Add("скрыто");
            }

            if (_step.IsTruncated)
            {
                flags.Add("сокращено");
            }

            if (_step.IsUncertain)
            {
                flags.Add("неопределённо");
            }

            if (_step.IsUnavailable)
            {
                flags.Add("нет данных");
            }

            return string.Join(" · ", flags);
        }
    }

    public bool HasTruthFlags => !string.IsNullOrWhiteSpace(TruthFlagsText);

    public bool MatchesIdentity(OperatorPlanStepSnapshot step) =>
        _indexIdentity == step.Index
        && _displayNumberIdentity == step.DisplayNumber
        && string.Equals(_instructionIdentity, step.Instruction, StringComparison.Ordinal)
        && string.Equals(_toolIdentity, step.Tool, StringComparison.Ordinal);

    public void Update(OperatorPlanStepSnapshot step, bool isCurrent)
    {
        _step = step;
        _isCurrent = isCurrent;
        OnPropertyChanged(nameof(DisplayNumberText));
        OnPropertyChanged(nameof(Instruction));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsCurrent));
        OnPropertyChanged(nameof(IsSuccess));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(IsWarning));
        OnPropertyChanged(nameof(IsInfo));
        OnPropertyChanged(nameof(IsNeutral));
        OnPropertyChanged(nameof(ToolText));
        OnPropertyChanged(nameof(DependencyText));
        OnPropertyChanged(nameof(ToolMetaText));
        OnPropertyChanged(nameof(ArgumentSummary));
        OnPropertyChanged(nameof(HasArgumentSummary));
        OnPropertyChanged(nameof(VerificationSummary));
        OnPropertyChanged(nameof(HasVerificationSummary));
        OnPropertyChanged(nameof(DetailsText));
        OnPropertyChanged(nameof(HasDetailsText));
        OnPropertyChanged(nameof(MessageSummary));
        OnPropertyChanged(nameof(HasMessageSummary));
        OnPropertyChanged(nameof(TruthFlagsText));
        OnPropertyChanged(nameof(HasTruthFlags));
    }

    private static string StatusLabel(OperatorPlanStepStatus status) => status switch
    {
        OperatorPlanStepStatus.Queued => "в очереди",
        OperatorPlanStepStatus.Running => "выполняется",
        OperatorPlanStepStatus.Verifying => "проверка",
        OperatorPlanStepStatus.Completed => "готово",
        OperatorPlanStepStatus.Failed => "ошибка",
        OperatorPlanStepStatus.VerificationFailed => "проверка не пройдена",
        OperatorPlanStepStatus.Blocked => "заблокирован",
        OperatorPlanStepStatus.Skipped => "пропущен",
        OperatorPlanStepStatus.Paused => "пауза",
        OperatorPlanStepStatus.Cancelled => "отменён",
        OperatorPlanStepStatus.ConfirmationRequired => "нужно подтверждение",
        _ => "неизвестно",
    };

    private static string RiskLabel(ToolRiskLevel riskLevel) => riskLevel switch
    {
        ToolRiskLevel.ReadOnly => "только чтение",
        ToolRiskLevel.LocalMutation => "локальные изменения",
        ToolRiskLevel.ExternalEffect => "внешний эффект",
        ToolRiskLevel.Destructive => "разрушительное действие",
        _ => "риск неизвестен",
    };
}
