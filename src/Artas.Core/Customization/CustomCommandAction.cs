namespace Artas.Core.Customization;

public sealed record CustomCommandAction(string Tool, IReadOnlyDictionary<string, object?> Arguments);
