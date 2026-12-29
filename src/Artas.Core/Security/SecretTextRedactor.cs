using System.Text.RegularExpressions;
using Artas.Core.Configuration;

namespace Artas.Core.Security;

public static partial class SecretTextRedactor
{
    public static bool ContainsLikelySecret(string text) =>
        !string.IsNullOrEmpty(text) && !string.Equals(Redact(text), text, StringComparison.Ordinal);

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var scrubbed = KeyValuePattern().Replace(text, match =>
        {
            var key = match.Groups["key"].Value;
            return SecretKeyClassifier.IsSecretKeyName(key)
                ? match.Groups["prefix"].Value + match.Groups["quote"].Value + "[REDACTED_SECRET]" + match.Groups["quote"].Value
                : match.Value;
        });

        foreach (var pattern in SecretValuePatterns())
        {
            scrubbed = pattern.Replace(scrubbed, "[REDACTED_SECRET]");
        }

        return scrubbed;
    }

    private static IEnumerable<Regex> SecretValuePatterns()
    {
        yield return LooseTokenPattern();
        yield return OpenAiTokenPattern();
        yield return AwsTokenPattern();
        yield return BearerTokenPattern();
        yield return PrivateKeyPattern();
    }

    [GeneratedRegex("\\b(?:sk|pk|api|key|token)[-_]?(?:proj|live|test)?[-_][A-Za-z0-9_-]{18,}\\b", RegexOptions.IgnoreCase)]
    private static partial Regex LooseTokenPattern();

    [GeneratedRegex("\\bsk-(?:proj-)?[A-Za-z0-9_-]{20,}\\b")]
    private static partial Regex OpenAiTokenPattern();

    [GeneratedRegex("\\b(?:AKIA|ASIA)[A-Z0-9]{16}\\b")]
    private static partial Regex AwsTokenPattern();

    [GeneratedRegex("\\bBearer\\s+[A-Za-z0-9._~+/=-]{20,}\\b", RegexOptions.IgnoreCase)]
    private static partial Regex BearerTokenPattern();

    [GeneratedRegex("-----BEGIN [A-Z ]*PRIVATE KEY-----[\\s\\S]+?-----END [A-Z ]*PRIVATE KEY-----")]
    private static partial Regex PrivateKeyPattern();

    [GeneratedRegex("(?<prefix>[\"']?(?<key>[A-Za-z0-9_. -]*(?:api[_-]?key|apikey|password|secret|token|credential|bearer|(?:deepseek|openai|anthropic|gemini|aws|azure|github|slack|telegram|huggingface)[-_]key)[A-Za-z0-9_. -]*)[\"']?\\s*:\\s*)(?<quote>[\"'])(?<value>[^\"']*)\\k<quote>", RegexOptions.IgnoreCase)]
    private static partial Regex KeyValuePattern();
}
