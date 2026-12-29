namespace Artas.AI.Usage;

public sealed record ProviderUsageSnapshot(
    int Requests,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    decimal EstimatedCostUsd);
