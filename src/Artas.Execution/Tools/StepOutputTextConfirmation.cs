using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Execution.Tools;

internal static class StepOutputTextConfirmation
{
    private const int MaxPreviewChars = 120;

    public static string Describe(string content)
    {
        var findings = PrivacyGateway.Scan(content);
        var preview = "content hidden: possible secrets detected";
        if (findings.Count == 0)
        {
            var (redacted, _) = PrivacyGateway.Redact(content);
            preview = ExternalTextSanitizer.SanitizeSingleLine(redacted, MaxPreviewChars);
        }

        return content.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " chars · «" + preview + "»";
    }
}
