namespace Artas.Core.Tools;

public sealed record ToolConfirmationFacts(
    string? Target = null,
    IReadOnlyList<string>? TargetPaths = null,
    int? ItemCount = null,
    long? ByteCount = null,
    bool? Irreversible = null,
    bool? PartialMutationPossible = null,
    string? ConsequenceSummary = null,
    string? CancellationMeaning = null,
    bool? InputInjection = null)
{
    public bool? LocalVisualVerification { get; init; }
}
