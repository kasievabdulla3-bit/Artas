namespace Artas.AI.Contracts;

public sealed record ReasoningResponse(
    string Text,
    ReasoningMode ActualMode,
    string ModelId,
    bool UsedExternalProvider,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    int TotalTokens = 0,
    decimal EstimatedCostUsd = 0m,
    int PrivacyRedactions = 0,
    bool PrivacyMinimized = false);
