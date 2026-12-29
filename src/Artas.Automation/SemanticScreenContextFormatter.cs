using System.Globalization;
using Artas.Automation.Contracts;
using Artas.Core.Security;

namespace Artas.Automation;

public static class SemanticScreenContextFormatter
{
    public static string Format(ScreenSemanticSnapshot snapshot, int maxChars = 1600)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.Available)
        {
            return Trim("Семантическое описание окна недоступно: " + (snapshot.Diagnostic ?? "неизвестная причина"), maxChars);
        }

        var lines = new List<string>
        {
            "window_title: \"" + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(snapshot.WindowTitle ?? string.Empty), 180) + "\"",
            "window_source: " + (snapshot.UsedLastExternalWindow ? "last external window before Artas palette" : snapshot.UsedStackingFallback ? "topmost external window behind Artas; possibly stale" : "current external window"),
            "elements_seen: " + snapshot.ScannedElementCount.ToString(CultureInfo.InvariantCulture) + "; shown: " + snapshot.Elements.Count.ToString(CultureInfo.InvariantCulture) + "; truncated: " + (snapshot.ScanTruncated ? "yes" : "no"),
        };
        for (var index = 0; index < snapshot.Elements.Count; index++)
        {
            var element = snapshot.Elements[index];
            lines.Add("- \"" + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(element.Name), 120) + "\" role=" + element.Role + " state=" + (element.Enabled ? "enabled" : "disabled") + (element.Value is null ? string.Empty : " value=\"" + ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(element.Value), 100) + "\""));
        }

        return Trim(string.Join('\n', lines), maxChars);
    }

    private static string Trim(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..Math.Max(0, maxChars - 24)] + "\n[screen context truncated]";
}
