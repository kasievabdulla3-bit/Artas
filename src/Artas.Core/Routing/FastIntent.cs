namespace Artas.Core.Routing;

public sealed record FastIntent(
    string Tool,
    IReadOnlyDictionary<string, object?> Arguments,
    double Confidence,
    string Source = "deterministic");
