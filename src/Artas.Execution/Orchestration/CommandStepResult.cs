using Artas.Core.Routing;
using Artas.Core.Tools;

namespace Artas.Execution.Orchestration;

public sealed record CommandStepResult(FastIntent Intent, ToolExecutionResult Result, int? PlanIndex = null, bool VerificationFailed = false, string? VerificationDetail = null, string? ToolMessage = null)
{
    public bool? VerificationMatches { get; init; }
}
