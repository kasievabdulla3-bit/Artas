namespace Artas.Core.Tools;

public sealed record ToolDefinition(
    string Name,
    string Description,
    ToolRiskLevel RiskLevel,
    bool UsesNetwork,
    bool TouchesFiles,
    bool CanInjectInput);
