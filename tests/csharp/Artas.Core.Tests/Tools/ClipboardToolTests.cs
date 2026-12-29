using Artas.Core.Clipboard;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ClipboardToolTests
{
    [Fact]
    public async Task ReadClipboardReturnsBoundedLocalText()
    {
        var clipboard = new FakeClipboardService { Text = new string('x', 5000) };
        var action = new GetClipboardToolAction(clipboard);

        var result = await action.ExecuteAsync(Request("get_clipboard"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("first 4000 chars of 5000 shown", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Null(result.OutputText);
    }

    [Fact]
    public async Task EmptyClipboardIsTruthful()
    {
        var action = new GetClipboardToolAction(new FakeClipboardService { Text = string.Empty });

        var result = await action.ExecuteAsync(Request("get_clipboard"), CancellationToken.None);

        Assert.Equal("Clipboard is empty.", result.Message);
        Assert.Equal(string.Empty, result.OutputText);
    }


    [Fact]
    public async Task ShortClipboardTextIsExposedAsCompleteBoundedOutput()
    {
        var action = new GetClipboardToolAction(new FakeClipboardService { Text = "hello clipboard" });

        var result = await action.ExecuteAsync(Request("get_clipboard"), CancellationToken.None);

        Assert.Equal("hello clipboard", result.OutputText);
    }

    [Fact]
    public async Task AutonomousSetClipboardRequiresExactConfirmationAndHidesSecretPreview()
    {
        const string secretLike = "api_key = abcdefghijklmnopqrstuvwxyz1234567890";
        var action = new SetClipboardToolAction(new FakeClipboardService());
        var validation = await action.ValidateAsync(Request("set_clipboard", secretLike, ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.RequiresConfirmation, validation.Status);
        Assert.Equal("clipboard://text", validation.ExactTarget);
        Assert.False(string.IsNullOrWhiteSpace(validation.ApprovalFingerprint));
        Assert.Contains("content hidden: possible secrets detected", validation.Explanation, StringComparison.Ordinal);
        Assert.DoesNotContain(secretLike, validation.Explanation, StringComparison.Ordinal);
    }


    [Fact]
    public async Task DirectSetClipboardIsAllowedWithoutConfirmationFatigue()
    {
        var action = new SetClipboardToolAction(new FakeClipboardService());
        var validation = await action.ValidateAsync(Request("set_clipboard", "one\n\u202Etwo\tthree"), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Allowed, validation.Status);
    }

    [Fact]
    public async Task SetClipboardWritesAndVerifiesReadback()
    {
        var clipboard = new FakeClipboardService();
        var action = new SetClipboardToolAction(clipboard);

        var result = await action.ExecuteAsync(Request("set_clipboard", "hello"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("hello", clipboard.Text);
    }

    [Fact]
    public async Task ReadbackMismatchIsFailure()
    {
        var clipboard = new FakeClipboardService { CorruptWrites = true };
        var action = new SetClipboardToolAction(clipboard);

        var result = await action.ExecuteAsync(Request("set_clipboard", "hello"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
    }

    [Fact]
    public async Task OversizedClipboardWriteIsBlocked()
    {
        var action = new SetClipboardToolAction(new FakeClipboardService());

        var validation = await action.ValidateAsync(Request("set_clipboard", new string('x', 50_001)), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
    }

    [Fact]
    public async Task UnavailableClipboardIsBlocked()
    {
        var action = new GetClipboardToolAction(new FakeClipboardService { Available = false });

        var validation = await action.ValidateAsync(Request("get_clipboard"), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
    }

    private static ToolExecutionRequest Request(string tool, string? text = null, ToolExecutionOrigin origin = ToolExecutionOrigin.DirectUser)
    {
        var args = new Dictionary<string, object?>();
        if (text is not null)
        {
            args["text"] = text;
        }

        return new ToolExecutionRequest(new FastIntent(tool, args, 1), null, null, origin);
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public string? Text { get; set; }

        public bool Available { get; set; } = true;

        public bool CorruptWrites { get; set; }

        public bool IsAvailable(out string? unavailableReason)
        {
            unavailableReason = Available ? null : "unavailable";
            return Available;
        }

        public Task<string?> GetTextAsync(CancellationToken cancellationToken) => Task.FromResult(Text);

        public Task SetTextAsync(string text, CancellationToken cancellationToken)
        {
            Text = CorruptWrites ? text + "corrupt" : text;
            return Task.CompletedTask;
        }
    }
}
