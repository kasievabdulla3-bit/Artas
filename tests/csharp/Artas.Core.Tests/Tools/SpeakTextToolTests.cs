using Artas.Core.Audio;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SpeakTextToolTests
{
    [Fact]
    public async Task DirectSpeechExecutesWithoutConfirmationAndNeverSpeaksSecrets()
    {
        var speech = new FakeSpeechService();
        var dispatcher = new ToolDispatcher([new SpeakTextToolAction(speech)]);
        var result = await dispatcher.ExecuteAsync(Request("ключ sk-2222222222bbbbbbbbbbbbbbbb"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(1, speech.Calls);
        Assert.Equal(SpeechTextPreparer.SecretReplacement, speech.LastText);
        Assert.Contains("not spoken", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-123", result.Message + result.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AutonomousSpeechRequiresExactPrivacyFilteredApproval()
    {
        var speech = new FakeSpeechService();
        var dispatcher = new ToolDispatcher([new SpeakTextToolAction(speech)]);
        var autonomous = Request("  Привет\nмир  ") with { Origin = ToolExecutionOrigin.AutonomousPlan };

        var first = await dispatcher.ExecuteAsync(autonomous, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.Equal(0, speech.Calls);
        Assert.Contains("privacy-filtered", first.Message, StringComparison.Ordinal);
        Assert.Contains("Привет мир", first.UserFacingDetail ?? string.Empty, StringComparison.Ordinal);
        Assert.NotNull(first.ApprovalFingerprint);

        var wrong = await dispatcher.ExecuteAsync(autonomous with { Approval = new ToolApproval("speak_text", "wrong") }, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, wrong.Status);
        Assert.Equal(0, speech.Calls);

        var approved = await dispatcher.ExecuteAsync(autonomous with { Approval = new ToolApproval("speak_text", first.ApprovalFingerprint!) }, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(1, speech.Calls);
        Assert.Equal("Привет мир", speech.LastText);
    }

    [Fact]
    public async Task AutonomousSecretSpeechApprovalBindsOnlySafeReplacement()
    {
        var speech = new FakeSpeechService();
        var dispatcher = new ToolDispatcher([new SpeakTextToolAction(speech)]);
        var autonomous = Request("token sk-2222222222bbbbbbbbbbbbbbbb") with { Origin = ToolExecutionOrigin.AutonomousPlan };

        var first = await dispatcher.ExecuteAsync(autonomous, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.DoesNotContain("sk-123", first.UserFacingDetail ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains(SpeechTextPreparer.SecretReplacement, first.UserFacingDetail ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DirectSpeechUsesConfiguredDefaultRateWhenRateIsOmitted()
    {
        var speech = new FakeSpeechService(defaultRate: 5);
        var dispatcher = new ToolDispatcher([new SpeakTextToolAction(speech)]);

        var result = await dispatcher.ExecuteAsync(Request("привет"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(5, speech.LastRate);
    }

    [Fact]
    public async Task UnavailableSpeechBackendBlocksTruthfullyWithoutExecution()
    {
        var speech = new FakeSpeechService(available: false);
        var dispatcher = new ToolDispatcher([new SpeakTextToolAction(speech)]);
        var result = await dispatcher.ExecuteAsync(Request("привет"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("unavailable", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, speech.Calls);
    }

    [Fact]
    public async Task DisabledSpeechSettingBlocksEvenExplicitSpeakCommand()
    {
        var speech = new FakeSpeechService(enabled: false);
        var dispatcher = new ToolDispatcher([new SpeakTextToolAction(speech)]);
        var result = await dispatcher.ExecuteAsync(Request("привет"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("disabled", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, speech.Calls);
    }

    [Fact]
    public void SpeechSchemaIsStrictAndCoveredByPlannerCatalog()
    {
        Assert.True(AutonomousToolArgumentSchemaCatalog.TryValidate("speak_text", new Dictionary<string, object?> { ["text"] = "hello", ["rate"] = 2 }, out _));
        Assert.False(AutonomousToolArgumentSchemaCatalog.TryValidate("speak_text", new Dictionary<string, object?> { ["text"] = "hello", ["rate"] = 11 }, out _));
        Assert.False(AutonomousToolArgumentSchemaCatalog.TryValidate("speak_text", new Dictionary<string, object?> { ["text"] = new string('x', 501) }, out _));
        Assert.False(AutonomousToolArgumentSchemaCatalog.TryValidate("speak_text", new Dictionary<string, object?> { ["text"] = "hello", ["extra"] = true }, out _));
    }

    private static ToolExecutionRequest Request(string text) =>
        new(new FastIntent("speak_text", new Dictionary<string, object?> { ["text"] = text }, .99, "test"), null, null);

    private sealed class FakeSpeechService(bool available = true, bool enabled = true, int defaultRate = 0) : ITextToSpeechService
    {
        public int Calls { get; private set; }
        public string? LastText { get; private set; }
        public int? LastRate { get; private set; }

        public int DefaultRate { get; private set; } = defaultRate;

        public void SetDefaultRate(int rate) => DefaultRate = Math.Clamp(rate, -10, 10);

        public SpeechCapability GetCapability() => available
            ? new SpeechCapability(true, "fake", null) { Enabled = IsEnabled }
            : new SpeechCapability(false, null, "fake backend unavailable") { Enabled = IsEnabled };

        public Task<SpeechSynthesisResult> SpeakAsync(string text, int? rate = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastText = SpeechTextPreparer.Prepare(text).Text;
            LastRate = rate ?? DefaultRate;
            return Task.FromResult(new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "spoken", "fake") { SafetySubstituted = SpeechTextPreparer.Prepare(text).SafetySubstituted });
        }

        public bool IsEnabled { get; private set; } = enabled;

        public bool HasPendingOrActiveSpeech => false;

        public void SetEnabled(bool enabled) => IsEnabled = enabled;

        public void Interrupt()
        {
        }

        public void Dispose()
        {
        }
    }
}
