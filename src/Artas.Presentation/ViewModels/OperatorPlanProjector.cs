using System.Text;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Presentation.Services;

namespace Artas.Presentation.ViewModels;

internal sealed class OperatorPlanProjector
{
    private const int MaxObjectiveChars = 220;
    private const int MaxStepMessageChars = 500;
    private const int MaxExactTextChars = 12_000;
    private readonly object _gate = new();
    private readonly Func<string?, ToolDefinition?> _definitionLookup;
    private IReadOnlyList<AutonomousStep> _plan = [];
    private readonly Dictionary<int, StepRuntimeState> _steps = new();
    private string _objective = string.Empty;
    private string? _planId;
    private string? _runId;
    private string? _trustedRootPath;
    private string? _errorSummary;
    private string? _recoverySummary;
    private string _exactTextFallback = string.Empty;
    private OperatorPlanPurpose _purpose;
    private OperatorPlanStatus _status;
    private bool _isRestored;
    private bool _hasUnavailableFields;
    private bool _inheritedPartialMutationPossible;
    private bool _inheritedIrreversibleActionsPossible;
    private bool _inheritedRiskAssessmentUncertain;
    private int? _currentStepIndex;
    private DateTimeOffset? _createdAtUtc;
    private DateTimeOffset? _startedAtUtc;
    private DateTimeOffset? _pausedAtUtc;
    private DateTimeOffset? _finishedAtUtc;

    public OperatorPlanProjector(Func<string?, ToolDefinition?> definitionLookup) => _definitionLookup = definitionLookup;

    public void Clear()
    {
        lock (_gate)
        {
            Reset();
        }
    }

    public void BeginPendingApproval(string objective, IReadOnlyList<AutonomousStep> plan, OperatorPlanPurpose purpose, string? trustedRootPath, string planId, string exactTextFallback, string? recoverySummary = null, bool inheritedPartialMutationPossible = false, bool inheritedIrreversibleActionsPossible = false, bool inheritedRiskAssessmentUncertain = false)
    {
        lock (_gate)
        {
            Reset();
            _objective = objective;
            _plan = plan;
            _purpose = purpose;
            _status = OperatorPlanStatus.ApprovalRequired;
            _trustedRootPath = string.IsNullOrWhiteSpace(trustedRootPath) ? null : trustedRootPath;
            _planId = planId;
            _exactTextFallback = exactTextFallback;
            _recoverySummary = recoverySummary;
            _inheritedPartialMutationPossible = inheritedPartialMutationPossible;
            _inheritedIrreversibleActionsPossible = inheritedIrreversibleActionsPossible;
            _inheritedRiskAssessmentUncertain = inheritedRiskAssessmentUncertain;
            _createdAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public void BeginExecution(string? runId, IReadOnlyList<CommandStepResult>? priorSteps)
    {
        lock (_gate)
        {
            if (_plan.Count == 0)
            {
                return;
            }

            _runId = runId ?? _runId;
            _status = OperatorPlanStatus.Running;
            _startedAtUtc ??= DateTimeOffset.UtcNow;
            _finishedAtUtc = null;
            _errorSummary = null;
            if (_purpose != OperatorPlanPurpose.Recovery)
            {
                _recoverySummary = null;
            }
            _currentStepIndex = null;
            if (priorSteps is not null)
            {
                foreach (var step in priorSteps)
                {
                    ApplyOutcomeLocked(step);
                }
            }

        }
    }

    public void ApplyStepStarted(AutonomousStepProgress progress)
    {
        lock (_gate)
        {
            var index = progress.StepNumber - 1;
            if (index < 0 || index >= _plan.Count || IsTerminal(_status))
            {
                return;
            }

            var currentStatus = RuntimeFor(index).Status;
            if (currentStatus is not (OperatorPlanStepStatus.Queued or OperatorPlanStepStatus.Running or OperatorPlanStepStatus.Paused or OperatorPlanStepStatus.ConfirmationRequired))
            {
                return;
            }

            _status = OperatorPlanStatus.Running;
            _startedAtUtc ??= DateTimeOffset.UtcNow;
            RuntimeFor(index).Status = OperatorPlanStepStatus.Running;
            _currentStepIndex = index;
        }
    }

    public void ApplyStepVerificationStarted(AutonomousStepProgress progress)
    {
        lock (_gate)
        {
            var index = progress.StepNumber - 1;
            if (index < 0 || index >= _plan.Count || IsTerminal(_status))
            {
                return;
            }

            var runtime = RuntimeFor(index);
            if (runtime.Status == OperatorPlanStepStatus.Running)
            {
                runtime.Status = OperatorPlanStepStatus.Verifying;
                _currentStepIndex = index;
            }
        }
    }

    public void ApplyStepFinished(AutonomousStepFinished finished)
    {
        lock (_gate)
        {
            if (finished.StepIndex < 0 || finished.StepIndex >= _plan.Count)
            {
                return;
            }

            var runtime = RuntimeFor(finished.StepIndex);
            runtime.Status = MapStepStatus(finished.Status, finished.VerificationFailed);
            runtime.Message = finished.Message;
            runtime.VerificationDetail = finished.VerificationDetail;
            runtime.VerificationFailed = finished.VerificationFailed;
            runtime.VerificationMatches = finished.VerificationMatches;
            runtime.DurationMs = finished.DurationMs;
            runtime.ActualTool = finished.Tool;
        }
    }

    public void ApplyResult(AutonomousOrchestrationResult result, string exactTextFallback)
    {
        lock (_gate)
        {
            if (result.Plan.Count != 0 && !ReferenceEquals(result.Plan, _plan))
            {
                _plan = result.Plan;
                _steps.Clear();
            }

            if (_plan.Count == 0)
            {
                return;
            }

            foreach (var step in result.Steps)
            {
                ApplyOutcomeLocked(step);
            }

            _runId = result.RunId ?? _runId;
            _exactTextFallback = exactTextFallback;
            _status = result.Status switch
            {
                AutonomousOrchestrationStatus.Completed => OperatorPlanStatus.Completed,
                AutonomousOrchestrationStatus.ConfirmationRequired => OperatorPlanStatus.ConfirmationRequired,
                AutonomousOrchestrationStatus.Blocked => OperatorPlanStatus.Blocked,
                AutonomousOrchestrationStatus.VerificationFailed => OperatorPlanStatus.VerificationFailed,
                AutonomousOrchestrationStatus.Cancelled => OperatorPlanStatus.Cancelled,
                AutonomousOrchestrationStatus.Paused => OperatorPlanStatus.Paused,
                _ => OperatorPlanStatus.Failed,
            };
            _errorSummary = _status is OperatorPlanStatus.Completed or OperatorPlanStatus.Paused or OperatorPlanStatus.ConfirmationRequired or OperatorPlanStatus.Cancelled
                ? null
                : result.Message;
            _recoverySummary = result.Recovery is not null
                ? "восстановление после шага " + (result.Recovery.FailedStepIndex + 1) + ": " + result.Recovery.Evidence
                : _purpose == OperatorPlanPurpose.Recovery
                    ? _recoverySummary
                    : null;
            _currentStepIndex = _status switch
            {
                OperatorPlanStatus.ConfirmationRequired => result.PendingStepIndex,
                OperatorPlanStatus.Paused => result.NextStepIndex,
                _ => null,
            };

            if (_status == OperatorPlanStatus.Paused)
            {
                _pausedAtUtc = DateTimeOffset.UtcNow;
                if (result.NextStepIndex is >= 0 && result.NextStepIndex < _plan.Count)
                {
                    RuntimeFor(result.NextStepIndex.Value).Status = OperatorPlanStepStatus.Paused;
                }
            }
            else if (_status == OperatorPlanStatus.ConfirmationRequired && result.PendingStepIndex is >= 0 && result.PendingStepIndex < _plan.Count)
            {
                RuntimeFor(result.PendingStepIndex.Value).Status = OperatorPlanStepStatus.ConfirmationRequired;
            }

            if (IsTerminal(_status))
            {
                _finishedAtUtc ??= DateTimeOffset.UtcNow;
            }
        }
    }

    public void RestorePaused(PausedAutonomousRun paused, string exactTextFallback)
    {
        lock (_gate)
        {
            Reset();
            _objective = paused.Command;
            _plan = paused.Plan;
            _purpose = OperatorPlanPurpose.Restored;
            _status = OperatorPlanStatus.Paused;
            _runId = paused.RunId;
            _trustedRootPath = string.IsNullOrWhiteSpace(paused.TrustedRootPath) ? null : paused.TrustedRootPath;
            _exactTextFallback = exactTextFallback;
            _pausedAtUtc = paused.PausedAtUtc;
            _isRestored = true;
            _hasUnavailableFields = true;
            foreach (var step in paused.Steps)
            {
                ApplyOutcomeLocked(step);
            }

            if (paused.NextStepIndex >= 0 && paused.NextStepIndex < paused.Plan.Count)
            {
                RuntimeFor(paused.NextStepIndex).Status = OperatorPlanStepStatus.Paused;
                _currentStepIndex = paused.NextStepIndex;
            }
        }
    }

    public void MarkCancelled()
    {
        lock (_gate)
        {
            if (_plan.Count == 0 || IsTerminal(_status))
            {
                return;
            }

            for (var index = 0; index < _plan.Count; index++)
            {
                var state = RuntimeFor(index);
                if (state.Status is OperatorPlanStepStatus.Queued or OperatorPlanStepStatus.Running or OperatorPlanStepStatus.Verifying or OperatorPlanStepStatus.Paused or OperatorPlanStepStatus.ConfirmationRequired)
                {
                    state.Status = OperatorPlanStepStatus.Cancelled;
                }
            }

            _currentStepIndex = null;
            _status = OperatorPlanStatus.Cancelled;
            _finishedAtUtc ??= DateTimeOffset.UtcNow;
        }
    }

    public OperatorPlanSnapshot? Build()
    {
        lock (_gate)
        {
            if (_plan.Count == 0)
            {
                return null;
            }

            var stepSnapshots = new List<OperatorPlanStepSnapshot>(_plan.Count);
            var anyStepUnavailable = false;
            var anyStepUncertain = false;
            var anyRedacted = false;
            var anyTruncated = false;
            var verificationSummaries = new List<string>();
            var partialMutationPossible = _inheritedPartialMutationPossible;
            var irreversibleActionsPossible = _inheritedIrreversibleActionsPossible;
            var riskAssessmentUncertain = _inheritedRiskAssessmentUncertain;
            for (var index = 0; index < _plan.Count; index++)
            {
                var step = _plan[index];
                _steps.TryGetValue(index, out var runtime);
                var instruction = Present(step.Instruction, 300);
                var argumentInspection = InspectArguments(step.Arguments);
                var argumentSummary = Present(AutonomousPlanTextFormatter.FormatArgumentSummary(step.Arguments), 800);
                var actualTool = runtime?.ActualTool ?? step.Tool;
                var definition = _definitionLookup(actualTool);
                var riskUnavailable = definition is null;
                var verificationSummary = BuildStepVerificationSummary(step, runtime);
                var verification = verificationSummary is null ? null : Present(verificationSummary, MaxStepMessageChars);
                var message = runtime?.Message is null ? null : Present(runtime.Message, MaxStepMessageChars);
                var stepUnavailable = riskUnavailable;
                var stepUncertain = runtime?.VerificationDetail is not null && runtime.VerificationMatches is null;
                anyStepUnavailable |= stepUnavailable;
                anyStepUncertain |= stepUncertain;
                anyRedacted |= instruction.IsRedacted || argumentInspection.IsRedacted || argumentSummary.IsRedacted || verification?.IsRedacted == true || message?.IsRedacted == true;
                anyTruncated |= instruction.IsTruncated || argumentInspection.IsTruncated || argumentSummary.IsTruncated || verification?.IsTruncated == true || message?.IsTruncated == true;
                if (verificationSummary is not null)
                {
                    verificationSummaries.Add((index + 1) + ": " + verificationSummary);
                }

                if (definition is not null && definition.RiskLevel == ToolRiskLevel.Destructive)
                {
                    irreversibleActionsPossible = true;
                }

                riskAssessmentUncertain |= riskUnavailable;
                if (runtime?.Status is OperatorPlanStepStatus.Completed or OperatorPlanStepStatus.Failed or OperatorPlanStepStatus.VerificationFailed or OperatorPlanStepStatus.Blocked or OperatorPlanStepStatus.Running or OperatorPlanStepStatus.Verifying
                    && (definition is null || definition.RiskLevel != ToolRiskLevel.ReadOnly || definition.TouchesFiles || definition.CanInjectInput))
                {
                    partialMutationPossible = true;
                }

                stepSnapshots.Add(new OperatorPlanStepSnapshot(
                    index,
                    index + 1,
                    instruction.Text,
                    actualTool,
                    argumentSummary.Text,
                    SnapshotList(AutonomousDependencyNormalizer.EffectiveDependencies(_plan, index)),
                    runtime?.Status ?? OperatorPlanStepStatus.Queued,
                    verification?.Text,
                    message?.Text,
                    runtime?.DurationMs,
                    definition?.RiskLevel,
                    definition?.UsesNetwork,
                    definition?.TouchesFiles,
                    definition?.CanInjectInput,
                    instruction.IsRedacted || argumentInspection.IsRedacted || argumentSummary.IsRedacted || verification?.IsRedacted == true || message?.IsRedacted == true,
                    instruction.IsTruncated || argumentInspection.IsTruncated || argumentSummary.IsTruncated || verification?.IsTruncated == true || message?.IsTruncated == true,
                    stepUncertain,
                    stepUnavailable));
            }

            var objective = Present(_objective, MaxObjectiveChars);
            var exactText = PresentMultiline(_exactTextFallback, MaxExactTextChars);
            var error = _errorSummary is null ? null : Present(_errorSummary, MaxStepMessageChars);
            var recovery = _recoverySummary is null ? null : Present(_recoverySummary, MaxStepMessageChars);
            var aggregateVerificationSummary = verificationSummaries.Count == 0
                ? null
                : Present(string.Join("\n", verificationSummaries.Take(4)) + (verificationSummaries.Count > 4 ? "\n…" : string.Empty), 1600);
            var trustedRoot = _trustedRootPath is null ? null : Present(_trustedRootPath, 240);
            anyRedacted |= objective.IsRedacted || exactText.IsRedacted || error?.IsRedacted == true || recovery?.IsRedacted == true || aggregateVerificationSummary?.IsRedacted == true || trustedRoot?.IsRedacted == true;
            anyTruncated |= objective.IsTruncated || exactText.IsTruncated || error?.IsTruncated == true || recovery?.IsTruncated == true || aggregateVerificationSummary?.IsTruncated == true || trustedRoot?.IsTruncated == true;
            var completedCount = stepSnapshots.Count(step => step.Status == OperatorPlanStepStatus.Completed);
            var currentStep = _status == OperatorPlanStatus.Running
                ? stepSnapshots.Where(step => step.Status is OperatorPlanStepStatus.Running or OperatorPlanStepStatus.Verifying).Select(step => (int?)step.Index).FirstOrDefault() ?? _currentStepIndex
                : _currentStepIndex;
            return new OperatorPlanSnapshot(
                _planId,
                _runId,
                objective.Text,
                _purpose,
                _status,
                stepSnapshots.AsReadOnly(),
                currentStep,
                completedCount,
                stepSnapshots.Count,
                trustedRoot?.Text,
                aggregateVerificationSummary?.Text,
                error?.Text,
                recovery?.Text,
                partialMutationPossible,
                irreversibleActionsPossible,
                riskAssessmentUncertain,
                _isRestored,
                anyRedacted,
                anyTruncated,
                _hasUnavailableFields || anyStepUnavailable || _planId is null,
                _createdAtUtc,
                _startedAtUtc,
                _pausedAtUtc,
                _finishedAtUtc,
                exactText.Text);
        }
    }

    private void Reset()
    {
        _plan = [];
        _steps.Clear();
        _objective = string.Empty;
        _planId = null;
        _runId = null;
        _trustedRootPath = null;
        _errorSummary = null;
        _recoverySummary = null;
        _exactTextFallback = string.Empty;
        _purpose = OperatorPlanPurpose.Initial;
        _status = OperatorPlanStatus.ApprovalRequired;
        _isRestored = false;
        _hasUnavailableFields = false;
        _inheritedPartialMutationPossible = false;
        _inheritedIrreversibleActionsPossible = false;
        _inheritedRiskAssessmentUncertain = false;
        _currentStepIndex = null;
        _createdAtUtc = null;
        _startedAtUtc = null;
        _pausedAtUtc = null;
        _finishedAtUtc = null;
    }

    private void ApplyOutcomeLocked(CommandStepResult outcome)
    {
        if (outcome.PlanIndex is not { } index || index < 0 || index >= _plan.Count)
        {
            return;
        }

        var runtime = RuntimeFor(index);
        runtime.Status = MapStepStatus(outcome.Result.Status, outcome.VerificationFailed);
        runtime.Message = outcome.Result.Message;
        runtime.VerificationDetail = outcome.VerificationDetail;
        runtime.VerificationFailed = outcome.VerificationFailed;
        runtime.VerificationMatches = outcome.VerificationMatches;
        runtime.ActualTool = outcome.Intent.Tool;
    }

    private StepRuntimeState RuntimeFor(int index)
    {
        if (!_steps.TryGetValue(index, out var runtime))
        {
            runtime = new StepRuntimeState();
            _steps[index] = runtime;
        }

        return runtime;
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<T> SnapshotList<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());

    private static string? BuildStepVerificationSummary(AutonomousStep step, StepRuntimeState? runtime)
    {
        var planned = step.Verification is null ? null : AutonomousPlanTextFormatter.FormatVerificationSummary(step.Verification);
        if (runtime?.VerificationDetail is null)
        {
            return planned;
        }

        return planned is null
            ? runtime.VerificationDetail
            : planned + " → " + runtime.VerificationDetail;
    }

    private static OperatorPlanStepStatus MapStepStatus(ToolExecutionStatus status, bool verificationFailed) => status switch
    {
        ToolExecutionStatus.Success when verificationFailed => OperatorPlanStepStatus.VerificationFailed,
        ToolExecutionStatus.Success => OperatorPlanStepStatus.Completed,
        ToolExecutionStatus.RequiresConfirmation => OperatorPlanStepStatus.ConfirmationRequired,
        ToolExecutionStatus.Cancelled => OperatorPlanStepStatus.Cancelled,
        ToolExecutionStatus.Blocked => OperatorPlanStepStatus.Blocked,
        ToolExecutionStatus.Skipped => OperatorPlanStepStatus.Skipped,
        _ => OperatorPlanStepStatus.Failed,
    };

    private static bool IsTerminal(OperatorPlanStatus status) => status is OperatorPlanStatus.Completed or OperatorPlanStatus.Failed or OperatorPlanStatus.VerificationFailed or OperatorPlanStatus.Blocked or OperatorPlanStatus.Cancelled;

    private static PresentedText Present(string value, int maxChars)
    {
        var redacted = SecretTextRedactor.Redact(value);
        var wasRedacted = !string.Equals(redacted, value, StringComparison.Ordinal) || redacted.Contains("[REDACTED_SECRET]", StringComparison.Ordinal);
        var wasTruncated = redacted.Length > maxChars;
        return new PresentedText(ExternalTextSanitizer.SanitizeSingleLine(redacted, maxChars), wasRedacted, wasTruncated);
    }

    private static PresentedText PresentMultiline(string value, int maxChars)
    {
        var redacted = SecretTextRedactor.Redact(value);
        var wasRedacted = !string.Equals(redacted, value, StringComparison.Ordinal) || redacted.Contains("[REDACTED_SECRET]", StringComparison.Ordinal);
        var wasTruncated = redacted.Length > maxChars;
        return new PresentedText(SanitizeMultiline(redacted, maxChars), wasRedacted, wasTruncated);
    }

    private static string SanitizeMultiline(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, maxChars));
        for (var index = 0; index < text.Length && builder.Length < maxChars; index++)
        {
            var character = text[index];
            if (character == '\r')
            {
                if (index + 1 >= text.Length || text[index + 1] != '\n')
                {
                    builder.Append('\n');
                }

                continue;
            }

            if (character == '\n')
            {
                builder.Append('\n');
            }
            else if (character == '\t')
            {
                builder.Append('⇥');
            }
            else if (char.IsControl(character) || System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Surrogate)
            {
                builder.Append('�');
            }
            else
            {
                builder.Append(character);
            }
        }

        if (text.Length > maxChars)
        {
            builder.Append('…');
        }

        return builder.ToString();
    }

    private static ArgumentInspection InspectArguments(IReadOnlyDictionary<string, object?> arguments)
    {
        var redacted = false;
        var truncated = false;
        foreach (var pair in arguments)
        {
            var redactedKey = SecretTextRedactor.Redact(pair.Key);
            redacted |= !string.Equals(redactedKey, pair.Key, StringComparison.Ordinal) || redactedKey.Contains("[REDACTED_SECRET]", StringComparison.Ordinal);
            truncated |= redactedKey.Length > 80;
            var text = pair.Value switch
            {
                null => "null",
                string textValue => textValue,
                IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                _ => pair.Value.ToString() ?? string.Empty,
            };
            var redactedText = SecretTextRedactor.Redact(text);
            redacted |= !string.Equals(redactedText, text, StringComparison.Ordinal) || redactedText.Contains("[REDACTED_SECRET]", StringComparison.Ordinal);
            truncated |= redactedText.Length > 160;
        }

        return new ArgumentInspection(redacted, truncated);
    }

    private sealed class StepRuntimeState
    {
        public OperatorPlanStepStatus Status { get; set; } = OperatorPlanStepStatus.Queued;
        public string? Message { get; set; }
        public string? VerificationDetail { get; set; }
        public bool VerificationFailed { get; set; }
        public bool? VerificationMatches { get; set; }
        public long? DurationMs { get; set; }
        public string? ActualTool { get; set; }
    }

    private sealed record PresentedText(string Text, bool IsRedacted, bool IsTruncated);

    private sealed record ArgumentInspection(bool IsRedacted, bool IsTruncated);
}
