using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Core.Memory;

public static class LocalMemoryText
{
    public static string NormalizeKey(string key) => Clean(key, 80);

    public static string Clean(string text, int limit)
    {
        var (redacted, _) = PrivacyGateway.Redact(text ?? string.Empty);
        var collapsed = string.Join(' ', redacted.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return ExternalTextSanitizer.SanitizeSingleLine(collapsed, limit);
    }
}
