using Artas.Core.Paths;
using Artas.Core.Routing;

namespace Artas.Core.Tools;

public sealed record ToolExecutionRequest(
    FastIntent Intent,
    TrustedRoot? TrustedRoot,
    ToolApproval? Approval,
    ToolExecutionOrigin Origin = ToolExecutionOrigin.DirectUser,
    IReadOnlySet<string>? StepOutputTextArguments = null);
