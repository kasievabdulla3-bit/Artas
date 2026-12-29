using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ComposeEmailToolAction(IDesktopLauncher launcher) : IToolAction
{
    internal const int MaxDraftChars = 8000;
    internal const int MaxRecipientChars = 254;
    internal const int MaxSubjectChars = 500;
    internal const int MaxBodyChars = 7500;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex LocalPartPattern = new(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(?:\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex DomainPattern = new(@"^(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$", RegexOptions.CultureInvariant, RegexTimeout);

    public ToolDefinition Definition { get; } = new("compose_email", "Open the default mail client with a bounded draft after exact approval; Artas never sends the message itself.", ToolRiskLevel.ExternalEffect, true, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!launcher.CanOpenUrls)
        {
            return Task.FromResult(ToolValidationResult.Blocked("No supported system opener is available for mailto drafts on this desktop."));
        }

        if (!TryReadDraft(request, out var draft, out var error))
        {
            return Task.FromResult(ToolValidationResult.Blocked(error!));
        }

        if (PrivacyGateway.Scan(draft.SecretScanText).Count != 0)
        {
            return Task.FromResult(ToolValidationResult.Blocked("The email draft appears to contain secret material; Artas does not hand secrets to a mail client."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var subjectPreview = string.IsNullOrWhiteSpace(draft.Subject) ? "без темы" : "«" + ExternalTextSanitizer.SanitizeSingleLine(PrivacyGateway.Redact(draft.Subject).Text, 80) + "»";
        var explanation = "Artas asks the default mail client to create a draft for " + draft.Recipient + " with subject " + subjectPreview + " and a hidden " + draft.Body.Length + "-character body. Artas does not send the message. The draft is passed to the local opener/mail client as a mailto URI; depending on the mail client and OS it may be synced, indexed or briefly visible to local process inspection. Cancel before approval leaves the mail client unopened.";
        var facts = new ToolConfirmationFacts(
            Target: draft.Recipient,
            ByteCount: Encoding.UTF8.GetByteCount(draft.SecretScanText),
            Irreversible: false,
            PartialMutationPossible: false,
            ConsequenceSummary: "Requests draft creation in the default mail client; Artas does not send it, but the mail client may sync or process it. Actual display depends on that client.",
            CancellationMeaning: "Before approval nothing is opened. After the client opens, Artas cannot reliably remove the draft.");
        return Task.FromResult(ToolValidationResult.RequiresConfirmation(explanation, CanonicalRecipientTarget(draft), Fingerprint(draft), facts));
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadDraft(request, out var draft, out var error))
        {
            return Task.FromResult(ToolExecutionResult.Blocked(error!));
        }

        if (PrivacyGateway.Scan(draft.SecretScanText).Count != 0)
        {
            return Task.FromResult(ToolExecutionResult.Blocked("The email draft appears to contain secret material; Artas does not hand secrets to a mail client."));
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            launcher.OpenUrl(BuildMailtoUri(draft));
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(ToolExecutionResult.Failed("The system opener could not be started for the mailto draft.", ex.Message));
        }

        return Task.FromResult(ToolExecutionResult.Success("Passed the draft to the system opener for " + draft.Recipient + ". Artas did not send the message; mail-client display and draft creation are asynchronous and not verified."));
    }

    internal static bool TryReadDraft(ToolExecutionRequest request, out EmailDraft draft, out string? error)
    {
        draft = EmailDraft.Empty;
        error = null;
        var recipient = request.Intent.Arguments.TryGetValue("to", out var toValue) && toValue is string to ? to.Trim() : string.Empty;
        var subject = request.Intent.Arguments.TryGetValue("subject", out var subjectValue) && subjectValue is string subjectText ? subjectText : string.Empty;
        var body = request.Intent.Arguments.TryGetValue("body", out var bodyValue) && bodyValue is string bodyText ? bodyText : string.Empty;

        if (!IsValidRecipient(recipient))
        {
            error = "The email recipient must be one bounded address of the form name@example.com.";
            return false;
        }

        if (subject.Length > MaxSubjectChars || subject.Any(character => char.IsControl(character) || character == '\x7f'))
        {
            error = $"Email subject must be at most {MaxSubjectChars} single-line visible characters.";
            return false;
        }

        if (body.Length == 0 || body.Length > MaxBodyChars || body.Any(character => (char.IsControl(character) || character == '\x7f') && character is not ('\r' or '\n' or '\t')))
        {
            error = $"Email body must be 1–{MaxBodyChars} characters; only tab and line-break control characters are allowed.";
            return false;
        }

        if (recipient.Length + subject.Length + body.Length > MaxDraftChars)
        {
            error = $"Email draft is limited to {MaxDraftChars} characters before URI encoding.";
            return false;
        }

        draft = new EmailDraft(recipient, subject, body);
        return true;
    }

    private static string CanonicalRecipientTarget(EmailDraft draft) =>
        "mailto:" + Uri.EscapeDataString(draft.Recipient).Replace("%40", "@", StringComparison.Ordinal);

    internal static Uri BuildMailtoUri(EmailDraft draft)
    {
        var recipient = Uri.EscapeDataString(draft.Recipient).Replace("%40", "@", StringComparison.Ordinal);
        var uriText = "mailto:" + recipient + "?subject=" + Uri.EscapeDataString(draft.Subject) + "&body=" + Uri.EscapeDataString(draft.Body);
        return new Uri(uriText, UriKind.Absolute);
    }

    private static bool IsValidRecipient(string recipient)
    {
        if (recipient.Length is 0 or > MaxRecipientChars || recipient.Any(character => char.IsControl(character) || char.IsWhiteSpace(character) || character == '\x7f'))
        {
            return false;
        }

        var separator = recipient.IndexOf('@');
        if (separator <= 0 || separator != recipient.LastIndexOf('@') || separator == recipient.Length - 1)
        {
            return false;
        }

        var localPart = recipient[..separator];
        var domain = recipient[(separator + 1)..];
        if (localPart.Length is 0 or > 64 || domain.Length is 0 or > 253)
        {
            return false;
        }

        try
        {
            return LocalPartPattern.IsMatch(localPart) && DomainPattern.IsMatch(domain);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string Fingerprint(EmailDraft draft)
    {
        static string LengthPrefixed(string value) => value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LengthPrefixed(draft.Recipient) + "|" + LengthPrefixed(draft.Subject) + "|" + LengthPrefixed(draft.Body))));
    }

    internal sealed record EmailDraft(string Recipient, string Subject, string Body)
    {
        public static EmailDraft Empty { get; } = new(string.Empty, string.Empty, string.Empty);

        public string SecretScanText => Recipient + "\n" + Subject + "\n" + Body;
    }
}
