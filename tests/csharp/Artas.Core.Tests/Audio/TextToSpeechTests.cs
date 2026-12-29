using Artas.Core.Audio;
using Artas.Infrastructure.Audio;
using Xunit;

namespace Artas.Core.Tests.Audio;

public sealed class TextToSpeechTests
{
    [Fact]
    public void SpeechPreparationCollapsesWhitespaceAndCapsLength()
    {
        var preparation = SpeechTextPreparer.Prepare("  hello\n\t world   again  ");
        Assert.Equal("hello world again", preparation.Text);
        Assert.False(preparation.Empty);

        var longPreparation = SpeechTextPreparer.Prepare(new string('x', SpeechTextPreparer.MaxSpeechChars + 100));
        Assert.Equal(SpeechTextPreparer.MaxSpeechChars, longPreparation.Text.Length);
    }

    [Fact]
    public void SpeechPreparationRemovesControlCharactersAndDoesNotSplitSurrogatePairs()
    {
        var controlled = SpeechTextPreparer.Prepare("a\u0007b\u001F c");
        Assert.Equal("ab c", controlled.Text);

        var prefix = new string('x', SpeechTextPreparer.MaxSpeechChars - 1) + "😀" + new string('y', 20);
        var preparation = SpeechTextPreparer.Prepare(prefix);
        Assert.Equal(SpeechTextPreparer.MaxSpeechChars - 1, preparation.Text.Length);
        Assert.False(preparation.Text.EndsWith((char)0xD800));
    }

    [Fact]
    public void SpeechPreparationNeverSpeaksSecretShapedText()
    {
        const string secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        var preparation = SpeechTextPreparer.Prepare("ключ " + secret);

        Assert.True(preparation.SafetySubstituted);
        Assert.Equal(SpeechTextPreparer.SecretReplacement, preparation.Text);
        Assert.DoesNotContain(secret, preparation.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServiceSelectsFirstAvailableBackendAndPreservesSafetyTruth()
    {
        var unavailable = new FakeSpeechBackend("unavailable", available: false);
        var available = new FakeSpeechBackend("available");
        using var service = new PlatformTextToSpeechService([unavailable, available]);

        var capability = service.GetCapability();
        Assert.True(capability.Available);
        Assert.Equal("available", capability.Backend);

        var result = await service.SpeakAsync("  привет\nмир  ", 3, CancellationToken.None);
        Assert.Equal(SpeechSynthesisStatus.Spoken, result.Status);
        Assert.Equal("привет мир", available.LastText);
        Assert.False(result.SafetySubstituted);
        Assert.Equal(0, unavailable.StartCount);
    }

    [Fact]
    public async Task ServiceSubstitutesSecretShapedTextBeforeBackend()
    {
        var backend = new FakeSpeechBackend("available");
        using var service = new PlatformTextToSpeechService([backend]);
        const string secret = "sk-2222222222bbbbbbbbbbbbbbbb";

        var result = await service.SpeakAsync("ключ " + secret, cancellationToken: CancellationToken.None);

        Assert.Equal(SpeechSynthesisStatus.Spoken, result.Status);
        Assert.True(result.SafetySubstituted);
        Assert.Equal(SpeechTextPreparer.SecretReplacement, backend.LastText);
        Assert.DoesNotContain(secret, backend.LastText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ServiceReportsUnavailableTruthfully()
    {
        using var service = new PlatformTextToSpeechService([new FakeSpeechBackend("missing", available: false)]);

        var capability = service.GetCapability();
        Assert.False(capability.Available);
        Assert.Contains("fake unavailable", capability.UnavailableReason, StringComparison.Ordinal);

        var result = await service.SpeakAsync("hello", cancellationToken: CancellationToken.None);
        Assert.Equal(SpeechSynthesisStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task ServiceSkipsExcessPendingSpeech()
    {
        var backend = new FakeSpeechBackend("blocking", blocking: true);
        using var service = new PlatformTextToSpeechService([backend]);

        var first = service.SpeakAsync("one", cancellationToken: CancellationToken.None);
        await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var queued = Enumerable.Range(2, 6).Select(index => service.SpeakAsync("speech " + index, cancellationToken: CancellationToken.None)).ToArray();
        var all = new[] { first }.Concat(queued).ToArray();

        Assert.Equal(2, queued.Count(task => task is { IsCompleted: true, Result.Status: SpeechSynthesisStatus.Skipped }));

        backend.Release.TrySetResult();
        var results = await Task.WhenAll(all);
        Assert.Equal(5, results.Count(result => result.Status == SpeechSynthesisStatus.Spoken));
        Assert.Equal(2, results.Count(result => result.Status == SpeechSynthesisStatus.Skipped));
        Assert.Equal(5, backend.StartCount);
        Assert.False(service.HasPendingOrActiveSpeech);
    }

    [Fact]
    public async Task InterruptCancelsActiveBackendSpeech()
    {
        var backend = new FakeSpeechBackend("blocking", blocking: true);
        using var service = new PlatformTextToSpeechService([backend]);
        var speech = service.SpeakAsync("long speech", cancellationToken: CancellationToken.None);
        await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        service.Interrupt();
        var result = await speech;

        Assert.Equal(SpeechSynthesisStatus.Cancelled, result.Status);
        Assert.False(service.HasPendingOrActiveSpeech);
    }

    [Fact]
    public async Task InterruptCancelsActiveAndQueuedSpeechBeforeBackendStart()
    {
        var backend = new FakeSpeechBackend("blocking", blocking: true);
        using var service = new PlatformTextToSpeechService([backend]);
        var active = service.SpeakAsync("active", cancellationToken: CancellationToken.None);
        await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var queued = service.SpeakAsync("queued", cancellationToken: CancellationToken.None);

        service.Interrupt();
        var results = await Task.WhenAll(active, queued);

        Assert.All(results, result => Assert.Equal(SpeechSynthesisStatus.Cancelled, result.Status));
        Assert.Equal(1, backend.StartCount);
        Assert.False(service.HasPendingOrActiveSpeech);
    }

    [Fact]
    public async Task DisabledOutputBlocksBeforeBackendAndCanBeReenabled()
    {
        var backend = new FakeSpeechBackend("available");
        using var service = new PlatformTextToSpeechService([backend], initiallyEnabled: false);

        var blocked = await service.SpeakAsync("hello", cancellationToken: CancellationToken.None);
        Assert.Equal(SpeechSynthesisStatus.Blocked, blocked.Status);
        Assert.Equal(0, backend.StartCount);
        Assert.False(service.GetCapability().Enabled);

        service.SetEnabled(true);
        var spoken = await service.SpeakAsync("hello", cancellationToken: CancellationToken.None);
        Assert.Equal(SpeechSynthesisStatus.Spoken, spoken.Status);
        Assert.Equal(1, backend.StartCount);
    }

    [Fact]
    public void PiperBackendRequiresCompleteAbsoluteConfigurationAndModelConfig()
    {
        var backend = new PiperSpeechBackend("relative-piper", "relative-model");
        Assert.False(backend.IsAvailable(out var reason));
        Assert.Contains("absolute", reason, StringComparison.Ordinal);

        var incomplete = new PiperSpeechBackend("", "/tmp/model.onnx");
        Assert.False(incomplete.IsAvailable(out var incompleteReason));
        Assert.Contains("incompletely", incompleteReason, StringComparison.Ordinal);
    }

    [Fact]
    public void PiperGgufValidationAcceptsMagicWithoutOnnxSidecarAndRejectsUnsupportedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-piper-gguf-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var gguf = Path.Combine(root, "voice.gguf");
            File.WriteAllBytes(gguf, [(byte)'G', (byte)'G', (byte)'U', (byte)'F', 1, 2, 3]);
            Assert.Null(PiperSpeechBackend.ValidateVoiceModelFiles(gguf));

            var fake = Path.Combine(root, "fake.gguf");
            File.WriteAllText(fake, "not a gguf");
            var error = PiperSpeechBackend.ValidateVoiceModelFiles(fake);
            Assert.Contains("GGUF", error, StringComparison.Ordinal);

            var unsupported = Path.Combine(root, "voice.bin");
            File.WriteAllBytes(unsupported, [1, 2, 3]);
            var unsupportedError = PiperSpeechBackend.ValidateVoiceModelFiles(unsupported);
            Assert.Contains("ONNX", unsupportedError, StringComparison.Ordinal);
            Assert.Contains("GGUF", unsupportedError, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PiperGgufInvocationUsesAudioCppOrCrispAsrCommandContract()
    {
        var audioCpp = PiperSpeechBackend.BuildGgufArguments(@"C:	tsudiocpp_cli.exe", @"C:oicesoice.gguf", @"C:	mp\out.wav", "Привет", 1.0);
        Assert.Equal(["--task", "tts", "--family", "piper_tts", "--model", @"C:oicesoice.gguf", "--backend", "cpu", "--text", "Привет", "--out", @"C:	mp\out.wav", "--request-option", "speed=1.00"], audioCpp);

        var crisp = PiperSpeechBackend.BuildGgufArguments(@"C:	ts\crispasr.exe", @"C:oicesoice.gguf", @"C:	mp\out.wav", "Привет", 1.0);
        Assert.Equal(["--backend", "piper", "-m", @"C:oicesoice.gguf", "--tts", "Привет", "--tts-output", @"C:	mp\out.wav"], crisp);
    }

    [Fact]
    public void WindowsSpeechScriptUsesStdinRussianVoiceAndNoDynamicEvaluation()
    {
        var script = WindowsPowerShellSpeechBackend.ScriptForRate(7);

        Assert.Contains("$ErrorActionPreference = 'Stop'", script, StringComparison.Ordinal);
        Assert.Contains("[Console]::In.ReadToEnd()", script, StringComparison.Ordinal);
        Assert.Contains("Culture.Name -like 'ru*'", script, StringComparison.Ordinal);
        Assert.Contains("$synthesizer.Rate = 7", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Invoke-Expression", script, StringComparison.Ordinal);
        Assert.DoesNotContain("RATE_VALUE", script, StringComparison.Ordinal);
    }


    [Fact]
    public async Task SelectedVoiceProviderDoesNotFallBackToSystemWhenUnavailable()
    {
        var selected = new FakeSpeechBackend("selected", available: false);
        var system = new FakeSpeechBackend("system", available: true);
        using var service = new PlatformTextToSpeechService([system], voiceResolver: new FixedVoiceResolver(selected));

        var capability = service.GetCapability();
        Assert.False(capability.Available);
        Assert.Equal("selected", capability.Backend);
        Assert.Contains("fake unavailable", capability.UnavailableReason, StringComparison.Ordinal);

        var result = await service.SpeakAsync("hello", cancellationToken: CancellationToken.None);
        Assert.Equal(SpeechSynthesisStatus.Unavailable, result.Status);
        Assert.Equal(0, system.StartCount);
    }

    [Fact]
    public async Task SelectedVoiceProviderIsUsedBeforePlatformFallbackWhenAvailable()
    {
        var selected = new FakeSpeechBackend("selected");
        var system = new FakeSpeechBackend("system");
        using var service = new PlatformTextToSpeechService([system], voiceResolver: new FixedVoiceResolver(selected));

        var result = await service.SpeakAsync("hello", cancellationToken: CancellationToken.None);

        Assert.Equal(SpeechSynthesisStatus.Spoken, result.Status);
        Assert.Equal(1, selected.StartCount);
        Assert.Equal(0, system.StartCount);
    }

    private sealed class FixedVoiceResolver(ISpeechSynthesisBackend backend) : IVoiceSpeechBackendResolver
    {
        public ISpeechSynthesisBackend? Resolve() => backend;
    }

    private sealed class FakeSpeechBackend(string name, bool available = true, bool blocking = false) : ISpeechSynthesisBackend
    {
        private int _startCount;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int StartCount => Volatile.Read(ref _startCount);
        public string? LastText { get; private set; }
        public string Name => name;

        public bool IsAvailable(out string? unavailableReason)
        {
            unavailableReason = available ? null : "fake unavailable";
            return available;
        }

        public async Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _startCount);
            LastText = text;
            try
            {
                if (blocking)
                {
                    Started.TrySetResult();
                    await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                return new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "spoken", Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "cancelled", Name);
            }
        }
    }
}
