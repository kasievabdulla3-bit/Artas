using System.Text.RegularExpressions;

namespace Artas.Core.Configuration;

public static partial class SecretKeyClassifier
{
    private static readonly string[] CredentialContexts =
    [
        "deepseek", "openai", "anthropic", "gemini", "google", "aws", "azure", "github", "slack", "telegram", "huggingface", "private", "access", "session", "master",
    ];

    public static bool IsSecretKeyName(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var lowered = key.ToLowerInvariant();
        if (lowered is "privacy_custom_block_on_secrets" or "privacy_custom_redact_secrets")
        {
            return false;
        }

        if (lowered.Contains("token_limit", StringComparison.Ordinal) || lowered.Contains("total_tokens", StringComparison.Ordinal) || lowered.Contains("hotkey", StringComparison.Ordinal))
        {
            return false;
        }

        if (lowered.Contains("api_key", StringComparison.Ordinal) ||
            lowered.Contains("api-key", StringComparison.Ordinal) ||
            lowered.Contains("apikey", StringComparison.Ordinal) ||
            lowered.Contains("password", StringComparison.Ordinal) ||
            lowered.Contains("secret", StringComparison.Ordinal) ||
            lowered.Contains("token", StringComparison.Ordinal) ||
            lowered.Contains("credential", StringComparison.Ordinal) ||
            lowered.Contains("bearer", StringComparison.Ordinal))
        {
            return true;
        }

        if (lowered.StartsWith("public_key", StringComparison.Ordinal) || lowered.StartsWith("publishable_key", StringComparison.Ordinal))
        {
            return false;
        }

        if (!KeyWordPattern().IsMatch(lowered))
        {
            return false;
        }

        return CredentialContexts.Any(lowered.Contains);
    }

    [GeneratedRegex("(?:^|[-_])key(?:$|[-_])")]
    private static partial Regex KeyWordPattern();
}
