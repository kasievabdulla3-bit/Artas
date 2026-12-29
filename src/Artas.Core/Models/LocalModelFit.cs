namespace Artas.Core.Models;

public sealed record LocalModelFit(LocalModelInfo Model, bool FitConfident, long BudgetMb, long RequirementMb);
