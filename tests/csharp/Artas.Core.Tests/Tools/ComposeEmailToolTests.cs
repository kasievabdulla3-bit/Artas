using System.Text.Json;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ComposeEmailToolTests
{
    private readonly FakeDesktopLauncher _launcher = new();
    private readonly ToolDispatcher _dispatcher;

    public ComposeEmailToolTests()
    {
        _dispatcher = new ToolDispatcher([new ComposeEmailToolAction(_launcher)]);
    }

    [Fact]
    public async Task ComposeEmailRequiresExactApprovalAndHidesBodyContent()
    {
        var request = Request("user@example.com", "Private subject", "private body with details");
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.Null(_launcher.OpenedUrl);
        Assert.Contains("does not send", first.Message, StringComparison.Ordinal);
        Assert.Contains("hidden", first.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private body with details", JsonSerializer.Serialize(first), StringComparison.Ordinal);
        Assert.NotNull(first.ConfirmationFacts);
        Assert.Equal("user@example.com", first.ConfirmationFacts!.Target);
        Assert.False(first.ConfirmationFacts.Irreversible);

        var approved = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("compose_email", first.ApprovalFingerprint!) }, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Contains("did not send", approved.Message, StringComparison.Ordinal);
        Assert.Contains("not verified", approved.Message, StringComparison.Ordinal);
        Assert.NotNull(_launcher.OpenedUrl);
        Assert.Equal("mailto", _launcher.OpenedUrl!.Scheme);
        Assert.Contains("body=private%20body%20with%20details", _launcher.OpenedUrl.OriginalString, StringComparison.Ordinal);
        Assert.Contains("subject=Private%20subject", _launcher.OpenedUrl.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComposeEmailApprovalDoesNotTransferToChangedBodyOrSubject()
    {
        var original = Request("user@example.com", "subject", "body one");
        var first = await _dispatcher.ExecuteAsync(original, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var changedBody = await _dispatcher.ExecuteAsync(Request("user@example.com", "subject", "body two") with { Approval = new ToolApproval("compose_email", first.ApprovalFingerprint!) }, CancellationToken.None);
        var changedSubject = await _dispatcher.ExecuteAsync(Request("user@example.com", "changed", "body one") with { Approval = new ToolApproval("compose_email", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changedBody.Status);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, changedSubject.Status);
        Assert.Null(_launcher.OpenedUrl);
    }

    [Fact]
    public async Task ComposeEmailRecipientEncodingPreventsUriParameterInjection()
    {
        var recipient = "user?subject=injected&body=x@example.com";
        var request = Request(recipient, "real subject", "real body");
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var approved = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("compose_email", first.ApprovalFingerprint!) }, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        var uri = _launcher.OpenedUrl!.OriginalString;
        var recipientPart = uri["mailto:".Length..uri.IndexOf('?', StringComparison.Ordinal)];
        Assert.Contains("%3Fsubject%3Dinjected%26body%3Dx", recipientPart, StringComparison.Ordinal);
        Assert.DoesNotContain("subject=injected", recipientPart, StringComparison.Ordinal);
        Assert.Contains("subject=real%20subject", uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComposeEmailUsesPercentEncodedSpacesRatherThanPlusSigns()
    {
        var request = Request("user@example.com", "sub ject", "two words");
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("compose_email", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Contains("two%20words", _launcher.OpenedUrl!.OriginalString, StringComparison.Ordinal);
        Assert.Contains("sub%20ject", _launcher.OpenedUrl!.OriginalString, StringComparison.Ordinal);
        Assert.DoesNotContain("two+words", _launcher.OpenedUrl.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComposeEmailBlocksSecretShapedDraftBeforeOpening()
    {
        var result = await _dispatcher.ExecuteAsync(Request("user@example.com", "subject", "password=supersecret123"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("secret", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(_launcher.OpenedUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("two@example@com")]
    [InlineData("user example.com")]
    public async Task ComposeEmailRejectsInvalidRecipients(string recipient)
    {
        var result = await _dispatcher.ExecuteAsync(Request(recipient, "subject", "body"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Null(_launcher.OpenedUrl);
    }

    [Fact]
    public async Task ComposeEmailEnforcesCombinedDraftCapAcrossRecipientSubjectAndBody()
    {
        var recipient = "user@example.com";
        var bodyLength = ComposeEmailToolAction.MaxDraftChars - recipient.Length - ComposeEmailToolAction.MaxSubjectChars + 1;
        var result = await _dispatcher.ExecuteAsync(Request(recipient, new string('s', ComposeEmailToolAction.MaxSubjectChars), new string('b', bodyLength)), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("limited", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComposeEmailRejectsOversizedAndUnsafeControlContent()
    {
        var oversized = await _dispatcher.ExecuteAsync(Request("user@example.com", "subject", new string('x', ComposeEmailToolAction.MaxDraftChars)), CancellationToken.None);
        var control = await _dispatcher.ExecuteAsync(Request("user@example.com", "subject", "bad\u0001body"), CancellationToken.None);
        var newline = Request("user@example.com", "subject", "first\nsecond");
        var newlineFirst = await _dispatcher.ExecuteAsync(newline, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, oversized.Status);
        Assert.Equal(ToolExecutionStatus.Blocked, control.Status);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, newlineFirst.Status);
    }

    [Fact]
    public void MailtoBuilderLeavesOneStructuralQueryDelimiter()
    {
        var uri = ComposeEmailToolAction.BuildMailtoUri(new ComposeEmailToolAction.EmailDraft("user@example.com", "a&b", "c?d"));

        Assert.Equal("mailto", uri.Scheme);
        Assert.Equal(1, uri.OriginalString.Count(character => character == '?'));
        Assert.Contains("a%26b", uri.OriginalString, StringComparison.Ordinal);
        Assert.Contains("c%3Fd", uri.OriginalString, StringComparison.Ordinal);
    }

    private static ToolExecutionRequest Request(string to, string subject, string body) =>
        new(new FastIntent("compose_email", new Dictionary<string, object?>
        {
            ["to"] = to,
            ["subject"] = subject,
            ["body"] = body,
        }, .95), null, null);

    private sealed class FakeDesktopLauncher : IDesktopLauncher
    {
        public bool CanOpenUrls => true;

        public bool CanOpenPaths => true;

        public Uri? OpenedUrl { get; private set; }

        public string? ResolveApplication(string name) => null;

        public void OpenUrl(Uri uri) => OpenedUrl = uri;

        public void OpenPath(string path)
        {
        }

        public void LaunchApplication(string executablePath)
        {
        }

        public void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory)
        {
        }
    }
}
