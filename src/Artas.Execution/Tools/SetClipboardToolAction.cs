using System.Security.Cryptography;
using System.Text;
using Artas.Core.Clipboard;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SetClipboardToolAction(IClipboardService clipboard) : IToolAction
{
    private const int MaxClipboardChars = 50_000;
    private const int MaxPreviewChars = 120;

    public ToolDefinition Definition { get; } = new("set_clipboard", "Replace clipboard text after exact content-bound confirmation.", ToolRiskLevel.LocalMutation, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!clipboard.IsAvailable(out var reason))
        {
            return Task.FromResult(ToolValidationResult.Blocked(reason ?? "Clipboard is unavailable."));
        }

        if (!TryGetText(request, out var text, out var error))
        {
            return Task.FromResult(ToolValidationResult.Blocked(error!));
        }

        var findings = PrivacyGateway.Scan(text);
        var preview = "content hidden: possible secrets detected";
        if (findings.Count == 0)
        {
            var (redacted, _) = PrivacyGateway.Redact(text);
            preview = ExternalTextSanitizer.SanitizeSingleLine(redacted, MaxPreviewChars);
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return Task.FromResult(ToolValidationResult.Allowed("clipboard://text"));
        }

        var detail = $"{text.Length} chars · «{preview}»";
        return Task.FromResult(ToolValidationResult.RequiresConfirmation(
            "Existing clipboard content will be replaced irreversibly until another copy operation. " + detail,
            "clipboard://text",
            Fingerprint(text)));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetText(request, out var text, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        try
        {
            await clipboard.SetTextAsync(text, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var readback = await clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
            if (!string.Equals(readback, text, StringComparison.Ordinal))
            {
                return ToolExecutionResult.Failed("Clipboard write could not be verified: readback content differs.");
            }

            return ToolExecutionResult.Success($"Copied {text.Length} chars to clipboard.");
        }
        catch (InvalidOperationException ex)
        {
            return ToolExecutionResult.Failed(ex.Message);
        }
    }

    private static bool TryGetText(ToolExecutionRequest request, out string text, out string? error)
    {
        text = string.Empty;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("text", out var value) || value is not string supplied || supplied.Length == 0)
        {
            error = "No text was supplied for clipboard copy.";
            return false;
        }

        if (supplied.Length > MaxClipboardChars)
        {
            error = $"Clipboard copy is limited to {MaxClipboardChars} chars per action.";
            return false;
        }

        text = supplied;
        return true;
    }

    private static string Fingerprint(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + text)));
}
