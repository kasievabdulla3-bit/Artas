namespace Artas.AI.Contracts;

public sealed record ReasoningRequest(
    string Prompt,
    ReasoningMode PreferredMode,
    bool ThinkingEnabled,
    bool PrivacySensitive,
    int MaxTokens = 1200,
    bool ContainsMemoryContext = false,
    string? ResponseJsonSchema = null,
    bool LocalFallbackAllowed = true,
    string? CorrelationId = null,
    int? StablePromptPrefixLength = null,
    bool CloudFallbackAllowed = true);
