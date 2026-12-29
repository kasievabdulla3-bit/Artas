namespace Artas.Core.Customization;

public sealed record CustomCommandDefinition(IReadOnlyList<string> Triggers, IReadOnlyList<CustomCommandAction> Actions, string Reply);
