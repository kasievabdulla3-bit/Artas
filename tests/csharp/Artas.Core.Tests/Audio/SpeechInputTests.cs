using System.Net;
using System.Security.Cryptography;
using Artas.Core.Audio;
using Artas.Core.Hardware;
using Artas.Core.Routing;
using Artas.Infrastructure.Audio;

namespace Artas.Core.Tests.Audio;

public sealed class SpeechInputTests
{
    [Theory]
    [InlineData("Джарвис, запусти террорию.")]
    [InlineData("Джарвис, можешь запустить террорию?")]
    [InlineData("Артас, пожалуйста, запусти мне игру Террарию!")]
    [InlineData("Открой терарию, пожалуйста")]
    [InlineData("Запущу Террорию")]
    [InlineData("Запустите рарию!")]
    [InlineData("Джарвис, пожалуйста, запустите рарию!")]
    public void VoiceLaunchCorrectsTheWholeGameName(string text)
    {
        var route = Assert.Single(DeterministicRouter.Match(VoiceCommandNormalizer.Normalize(text))!);
        Assert.Equal("launch_app", route.Tool);
        Assert.Equal("Terraria", route.Arguments["name"]);
    }

    [Fact]
    public void VoiceCorrectionDoesNotRewriteContentOrRepeatFailedCommands()
    {
        Assert.Equal("создай файл t.txt с текстом террорию", VoiceCommandNormalizer.Normalize("создай файл t.txt с текстом террорию"));
        var memory = Artas.Core.Assistant.ArtasAssistantPersona.ConversationHistory("> запусти террорию\n\n[Blocked] launch_app: ошибка\n\n> привет\n\nПривет, сэр.");
        Assert.DoesNotContain("террорию",memory);
        Assert.Contains("привет",memory);
    }

    [Theory]
    [InlineData("Открою папку документы.", "открой папку документы.")]
    [InlineData("Запусти браузер!", "запусти браузер")]
    [InlineData("Сделаем громкость 10.", "сделай громкость 10.")]
    [InlineData("Создать текстовый файл отчёт.", "создай текстовый файл отчёт.")]
    [InlineData("Пожалуйста, открой папку документы.", "открой папку документы.")]
    [InlineData("я открою папку документы.", "я открою папку документы.")]
    public void VoiceCommandNormalizerCanonicalizesMeasuredAsrVariants(string input, string expected)
    {
        Assert.Equal(expected, VoiceCommandNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("Открою папку документы и создам файл отчёт.", "открой папку документы и создай файл отчёт.")]
    [InlineData("Запущу браузер, потом открою папку!", "запусти браузер, потом открой папку")]
    [InlineData("Сделаем громкость 10; затем закрою окно?", "сделай громкость 10; затем закрой окно")]
    [InlineData("я открою папку и создам файл.", "я открою папку и создам файл.")]
    public void VoiceCommandNormalizerCanonicalizesCompoundClauseVerbs(string input, string expected)
    {
        Assert.Equal(expected, VoiceCommandNormalizer.Normalize(input));
    }

    [Fact]
    public void VoiceCommandNormalizerDoesNotNormalizeFreeFormTextAfterMarker()
    {
        Assert.Equal(
            "создай файл note.txt с текстом привет и открою папку",
            VoiceCommandNormalizer.Normalize("Создам файл note.txt с текстом привет и открою папку"));
        Assert.Equal(
            "открой папку и создай файл note.txt с текстом привет и открою папку!",
            VoiceCommandNormalizer.Normalize("Открою папку и создам файл note.txt с текстом привет и открою папку!"));
    }

    [Fact]
    public void VoiceCommandNormalizerPreservesFreeFormTerminalExclamation()
    {
        Assert.Equal("напиши привет!", VoiceCommandNormalizer.Normalize("Напиши привет!"));
        Assert.Equal("создай файл note.txt с текстом привет!", VoiceCommandNormalizer.Normalize("Создам файл note.txt с текстом привет!"));
        Assert.Equal("запусти браузер", VoiceCommandNormalizer.Normalize("Запущу браузер!"));
    }

    [Fact]
    public void NormalizedCompoundWhisperCommandReachesDeterministicRouterSequence()
    {
        var intents = DeterministicRouter.Match(VoiceCommandNormalizer.Normalize("Открою папку документы и создам файл report.txt."));

        Assert.NotNull(intents);
        Assert.Equal(2, intents.Count);
        Assert.Equal("open_folder", intents[0].Tool);
        Assert.Equal("create_file", intents[1].Tool);
    }

    [Theory]
    [InlineData("Открою папку документы.")]
    [InlineData("Запусти браузер!")]
    [InlineData("Сделаем громкость 10.")]
    public void NormalizedMeasuredWhisperVariantsReachDeterministicRouter(string transcript)
    {
        Assert.NotNull(DeterministicRouter.Match(VoiceCommandNormalizer.Normalize(transcript)));
    }

    [Theory]
    [InlineData("Создаю папку на рабочем столе, назови ее привет новый мир.", "рабочий стол/привет новый мир")]
    [InlineData("создай папку, привет, рабочими стали", "рабочий стол/привет")]
    [InlineData("Сознаю папку \"player\" на работе встали.", "рабочий стол/player")]
    public void LiveWhisperFolderCommandCorruptionsReachCreateFolderRoute(string transcript, string expectedPath)
    {
        var normalized = VoiceCommandNormalizer.Normalize(transcript);
        var intent = Assert.Single(DeterministicRouter.Match(normalized)!);

        Assert.Equal("create_folder", intent.Tool);
        Assert.Equal(expectedPath, intent.Arguments["path"]);
    }

    [Fact]
    public void MisheardDesktopLocationNormalizationPreservesFreeFormText()
    {
        const string transcript = "Создам файл note.txt с текстом привет, рабочими стали";

        Assert.Equal(
            "создай файл note.txt с текстом привет, рабочими стали",
            VoiceCommandNormalizer.Normalize(transcript));
    }

    [Fact]
    public void PinnedWhisperCatalogContainsExactArtifactFacts()
    {
        var tiny = SpeechRecognitionModelCatalog.ForKey("tiny");
        var baseModel = SpeechRecognitionModelCatalog.ForKey("base");
        var small = SpeechRecognitionModelCatalog.ForKey(null);

        Assert.Equal("whisper-tiny-q5_0", tiny.Id);
        Assert.Equal(29_875_721, tiny.SizeBytes);
        Assert.Equal("bf65504605bf1b8c7775b641aae82990010ea27d589e3b84ac82592cbdd38ed0", tiny.Sha256);
        Assert.Equal(55_295_433, baseModel.SizeBytes);
        Assert.Equal("0238cb211a43e8ec0c64c0c4f98d4dbd22682579fa2ab20b49f083c529e7d1f3", baseModel.Sha256);
        Assert.Equal(175_209_663, small.SizeBytes);
        Assert.Equal("23ad5215d37677f8eb8cbc41b4d0d4e451229f811be5206ff116dd9337eba748", small.Sha256);
        Assert.StartsWith("https://huggingface.co/sandrohanea/whisper.net/resolve/v5/q5_0/", tiny.Url, StringComparison.Ordinal);
        tiny.ValidateDefinition();
        baseModel.ValidateDefinition();
        small.ValidateDefinition();
    }

    [Fact]
    public void VoiceAudioPreparerRemovesDcOffsetAndBoundsGain()
    {
        var quietNoise = Enumerable.Repeat(0.25f, 3200).ToArray();
        quietNoise[10] = 0.35f;
        var preparedNoise = VoiceAudioPreparer.Prepare(quietNoise);
        Assert.True(preparedNoise.Max(Math.Abs) <= 0.1f);
        Assert.True(Math.Abs(preparedNoise.Average()) < 0.0001f);

        var speechLike = new float[16000];
        for (var index = 0; index < speechLike.Length; index++)
        {
            var activeFrame = (index / 1600) % 2 == 0;
            speechLike[index] = activeFrame ? (float)(Math.Sin(index * 0.11) * 0.05) : 0.001f;
        }

        var preparedSpeech = VoiceAudioPreparer.Prepare(speechLike);
        Assert.True(preparedSpeech.Max(Math.Abs) > 0.1f);

        var loud = new float[] { -1.4f, 1.4f, 0f };
        var preparedLoud = VoiceAudioPreparer.Prepare(loud);
        Assert.True(preparedLoud.All(sample => sample is >= -1f and <= 1f));
    }

    [Fact]
    public void VoiceAudioPreparerDetectsSpeechDynamicsIndependentlyOfAbsoluteLoudness()
    {
        var speechLike = new float[16000];
        for (var index = 0; index < speechLike.Length; index++)
        {
            var activeFrame = (index / 1600) % 2 == 0;
            speechLike[index] = activeFrame ? (float)(Math.Sin(index * 0.11) * 0.005) : 0.0001f;
        }

        Assert.True(VoiceAudioPreparer.HasSpeechLikeActivity(speechLike));
        Assert.True(VoiceAudioPreparer.Prepare(speechLike).Max(Math.Abs) > 0.005f);
    }

    [Fact]
    public void VoiceAudioPreparerRejectsUniformWhiteNoiseEvenWhenItIsNotConstantDc()
    {
        var noise = new float[16000];
        var random = new Random(42);
        for (var index = 0; index < noise.Length; index++)
        {
            noise[index] = (float)((random.NextDouble() - 0.5) * 0.02);
        }

        Assert.False(VoiceAudioPreparer.HasSpeechLikeActivity(noise));
    }

    [Fact]
    public void VoiceEndpointDetectorRequiresSpeechThenSustainedSilence()
    {
        var detector = new VoiceEndpointDetector();
        Assert.False(detector.Update(0.001, 0.1));
        Assert.False(detector.SpeechDetected);
        Assert.False(detector.Update(0.03, 0.2));
        Assert.False(detector.SpeechDetected);
        Assert.False(detector.Update(0.03, 0.25));
        Assert.True(detector.SpeechDetected);
        Assert.False(detector.Update(0.001, 0.5));
        Assert.False(detector.Update(0.001, 1.4));
        Assert.True(detector.Update(0.001, 1.6));
    }

    [Fact]
    public void VoiceEndpointDetectorIgnoresIsolatedTransientBeforeSpeech()
    {
        var detector = new VoiceEndpointDetector();
        Assert.False(detector.Update(0.001, 0.1));
        Assert.False(detector.Update(0.05, 0.2));
        Assert.False(detector.SpeechDetected);
        Assert.False(detector.Update(0.001, 0.3));
        Assert.False(detector.SpeechDetected);
    }

    [Fact]
    public void VoiceEndpointDetectorHonorsMaxDurationEvenWhenAutoStopDisabled()
    {
        var detector = new VoiceEndpointDetector();
        Assert.False(detector.Update(0.03, 119.9, autoStopEnabled: false));
        Assert.True(detector.Update(0.03, 120.0, autoStopEnabled: false));
    }

    [Fact]
    public async Task SpeechModelStoreAcceptsOnlyExactHashMatchedExistingModel()
    {
        using var directory = new TemporaryDirectory();
        var bytes = RandomBytes(2048);
        var artifact = CreateArtifact(bytes);
        File.WriteAllBytes(Path.Combine(directory.Path, artifact.FileName), bytes);
        using var store = new SpeechRecognitionModelStore(new HttpClient(new StaticSpeechModelHandler(bytes)), directory.Path, artifact);

        Assert.True(store.TryGetReadyModelPath(out var path, out var error));
        Assert.EndsWith(artifact.FileName, path, StringComparison.Ordinal);
        Assert.Null(error);
    }

    [Fact]
    public async Task SpeechModelStoreDoesNotOverwriteInvalidExistingModel()
    {
        using var directory = new TemporaryDirectory();
        var expected = RandomBytes(2048);
        var invalid = RandomBytes(2048);
        var artifact = CreateArtifact(expected);
        var target = Path.Combine(directory.Path, artifact.FileName);
        File.WriteAllBytes(target, invalid);
        var handler = new StaticSpeechModelHandler(expected);
        using var store = new SpeechRecognitionModelStore(new HttpClient(handler), directory.Path, artifact);

        store.EnsureStarted(userInitiated: true);
        await WaitForSnapshotAsync(store, SpeechModelDownloadStatus.Error);

        Assert.Equal(invalid, File.ReadAllBytes(target));
        Assert.Equal(0, handler.Requests);
        Assert.False(store.TryGetReadyModelPath(out _, out var error));
        Assert.Contains("не перезаписывает", error ?? store.Snapshot.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpeechModelStoreDownloadsVerifiesAndAtomicallyInstallsModel()
    {
        using var directory = new TemporaryDirectory();
        var bytes = RandomBytes(4096);
        var artifact = CreateArtifact(bytes);
        var handler = new StaticSpeechModelHandler(bytes);
        using var store = new SpeechRecognitionModelStore(new HttpClient(handler), directory.Path, artifact);

        Assert.True(store.EnsureStarted(userInitiated: true));
        await WaitForSnapshotAsync(store, SpeechModelDownloadStatus.Done);

        Assert.Equal(1, handler.Requests);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory.Path, artifact.FileName)));
        Assert.False(File.Exists(Path.Combine(directory.Path, artifact.FileName + ".part")));
        Assert.True(store.TryGetReadyModelPath(out _, out var error));
        Assert.Null(error);
    }

    [Fact]
    public async Task SpeechModelStoreRejectsHashMismatchAndDeletesPartialArtifact()
    {
        using var directory = new TemporaryDirectory();
        var expected = RandomBytes(2048);
        var delivered = RandomBytes(2048);
        var artifact = CreateArtifact(expected);
        var handler = new StaticSpeechModelHandler(delivered);
        using var store = new SpeechRecognitionModelStore(new HttpClient(handler), directory.Path, artifact);

        store.EnsureStarted(userInitiated: true);
        await WaitForSnapshotAsync(store, SpeechModelDownloadStatus.Error);

        Assert.Equal(3, handler.Requests);
        Assert.False(File.Exists(Path.Combine(directory.Path, artifact.FileName)));
        Assert.False(File.Exists(Path.Combine(directory.Path, artifact.FileName + ".part")));
        Assert.Contains("SHA-256", store.Snapshot.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VoiceInputServiceTranscribesSpeechThroughNormalServiceFlow()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber();
        using var service = new PlatformVoiceInputService([backend], transcriber);

        var start = await service.StartCaptureAsync();
        Assert.True(start.Started);
        Assert.Equal(VoiceInputPhase.Recording, service.Phase);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.05);

        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Transcribed, result.Status);
        Assert.Equal("который час", result.Text);
        Assert.Equal(1, transcriber.TranscribeCalls);
        Assert.Equal(backend.Session.Samples, transcriber.LastSamples);
        Assert.Equal(VoiceInputPhase.Idle, service.Phase);
    }

    [Fact]
    public async Task VoiceInputServiceDoesNotTranscribeSilenceOnlyRecording()
    {
        var backend = new FakeCaptureBackend(new float[16000]);
        var transcriber = new FakeSpeechTranscriber();
        using var service = new PlatformVoiceInputService([backend], transcriber);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.0);
        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Empty, result.Status);
        Assert.Equal(0, transcriber.TranscribeCalls);
        Assert.Contains("речь", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VoiceInputServiceDoesNotTranscribeConstantToneEvenWhenEndpointLevelIsHigh()
    {
        var tone = new float[16000];
        for (var index = 0; index < tone.Length; index++)
        {
            tone[index] = (float)(Math.Sin(index * 0.3) * 0.08);
        }

        var backend = new FakeCaptureBackend(tone);
        var transcriber = new FakeSpeechTranscriber();
        using var service = new PlatformVoiceInputService([backend], transcriber);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.08);
        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Empty, result.Status);
        Assert.Equal(0, transcriber.TranscribeCalls);
        Assert.Contains("характерной динамикой", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VoiceInputServiceRejectsTooShortAndTruncatedAudioWithoutTranscription()
    {
        var shortBackend = new FakeCaptureBackend(samples: new float[1600]);
        var shortTranscriber = new FakeSpeechTranscriber();
        using (var service = new PlatformVoiceInputService([shortBackend], shortTranscriber))
        {
            Assert.True((await service.StartCaptureAsync()).Started);
            shortBackend.Session.DurationSeconds = 0.1;
            shortBackend.Session.EmitLevel(0.05);
            var result = await service.StopAndTranscribeAsync();
            Assert.Equal(VoiceInputResultStatus.TooShort, result.Status);
            Assert.Equal(0, shortTranscriber.TranscribeCalls);
        }

        var truncatedBackend = new FakeCaptureBackend(truncated: true);
        var truncatedTranscriber = new FakeSpeechTranscriber();
        using var truncatedService = new PlatformVoiceInputService([truncatedBackend], truncatedTranscriber);
        Assert.True((await truncatedService.StartCaptureAsync()).Started);
        truncatedBackend.Session.DurationSeconds = 2;
        truncatedBackend.Session.EmitLevel(0.05);
        var truncatedResult = await truncatedService.StopAndTranscribeAsync();
        Assert.Equal(VoiceInputResultStatus.TooLong, truncatedResult.Status);
        Assert.Equal(0, truncatedTranscriber.TranscribeCalls);
    }

    [Fact]
    public void VoiceTranscriptionTimeoutScalesWithBoundedAudioDuration()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), PlatformVoiceInputService.DefaultTranscriptionTimeout(TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.FromSeconds(95), PlatformVoiceInputService.DefaultTranscriptionTimeout(TimeSpan.FromSeconds(40)));
        Assert.Equal(TimeSpan.FromSeconds(180), PlatformVoiceInputService.DefaultTranscriptionTimeout(TimeSpan.FromSeconds(120)));
    }

    [Fact]
    public async Task VoiceInputServiceTimesOutAndDoesNotHangWhenTranscriberIgnoresCancellation()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber
        {
            TranscribeHandler = async _ =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None);
                return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Transcribed, "слишком поздно", Backend: "fake");
            },
        };
        using var service = new PlatformVoiceInputService(
            [backend],
            transcriber,
            enabled: true,
            autoStopEnabled: true,
            transcriptionTimeoutSelector: _ => TimeSpan.FromMilliseconds(50));

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.05);
        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Failed, result.Status);
        Assert.Null(result.Text);
        Assert.Contains("лимит времени", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ничего не выполнено", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VoiceInputServiceDoesNotUseCoarseEndpointLevelAsAnAuthoritativeTranscriptionGate()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber();
        using var service = new PlatformVoiceInputService([backend], transcriber);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Transcribed, result.Status);
        Assert.Equal(1, transcriber.TranscribeCalls);
    }

    [Fact]
    public async Task VoiceInputServiceDisclosesRejectedTranscriptReasonWithoutText()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber
        {
            TranscribeHandler = _ => Task.FromResult(new SpeechTranscriptionResult(
                SpeechTranscriptionStatus.Empty,
                string.Empty,
                "повторяющийся артефакт распознавания",
                "fake")),
        };
        using var service = new PlatformVoiceInputService([backend], transcriber);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.05);
        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Empty, result.Status);
        Assert.Null(result.Text);
        Assert.Contains("повторяющийся артефакт", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ничего не выполнено", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VoiceInputServiceRequestsAutoStopOnceAfterSpeechAndSilence()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber();
        using var service = new PlatformVoiceInputService([backend], transcriber);
        var autoStopCount = 0;
        service.AutoStopRequested += (_, _) => autoStopCount++;

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 0.2;
        backend.Session.EmitLevel(0.04);
        backend.Session.DurationSeconds = 0.25;
        backend.Session.EmitLevel(0.04);
        backend.Session.DurationSeconds = 0.4;
        backend.Session.EmitLevel(0.0);
        backend.Session.DurationSeconds = 1.6;
        backend.Session.EmitLevel(0.0);
        backend.Session.DurationSeconds = 2.0;
        backend.Session.EmitLevel(0.0);

        Assert.Equal(1, autoStopCount);
    }

    [Fact]
    public void VoiceInputServiceValidatesExactInputDeviceBeforeApplyingSelection()
    {
        var backend = new FakeCaptureBackend();
        using var service = new PlatformVoiceInputService([backend], new FakeSpeechTranscriber());

        Assert.True(service.TrySetInputDevice("fake", out var error));
        Assert.Null(error);
        Assert.Equal("fake", service.ConfiguredInputDeviceName);
        Assert.Equal("fake", backend.ConfiguredDeviceName);

        Assert.False(service.TrySetInputDevice("missing", out error));
        Assert.Contains("не найден", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("fake", service.ConfiguredInputDeviceName);

        Assert.True(service.TrySetInputDevice(string.Empty, out error));
        Assert.Equal(string.Empty, service.ConfiguredInputDeviceName);
    }

    [Fact]
    public async Task VoiceInputServiceDiscardsEvenUncooperativeTranscriptionAfterCancel()
    {
        var backend = new FakeCaptureBackend();
        var transcriptionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transcriber = new FakeSpeechTranscriber
        {
            TranscribeHandler = async token =>
            {
                transcriptionStarted.TrySetResult();
                await Task.Delay(150, CancellationToken.None);
                return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Transcribed, "dangerous hallucination", Backend: "fake");
            },
        };
        using var service = new PlatformVoiceInputService([backend], transcriber);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.05);
        var stopTask = service.StopAndTranscribeAsync();
        await transcriptionStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        service.Cancel();
        var result = await stopTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(VoiceInputResultStatus.Cancelled, result.Status);
        Assert.Null(result.Text);
        Assert.Contains("отброшен", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VoiceInputServiceStartsModelPreparationWhenTranscriberIsNotReady()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber { Available = false, PreparationRunning = true };
        using var service = new PlatformVoiceInputService([backend], transcriber);

        var result = await service.StartCaptureAsync();

        Assert.False(result.Started);
        Assert.Equal(1, transcriber.PrepareCalls);
        Assert.Equal(0, backend.StartCalls);
        Assert.Contains("загружается", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VoiceInputServiceCancelStopsCaptureAndCancelsTranscription()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber
        {
            TranscribeHandler = async token =>
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Empty, string.Empty, Backend: "fake");
                }
                catch (OperationCanceledException)
                {
                    return new SpeechTranscriptionResult(SpeechTranscriptionStatus.Cancelled, string.Empty, Backend: "fake");
                }
            },
        };
        using var service = new PlatformVoiceInputService([backend], transcriber);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.05);
        var stopTask = service.StopAndTranscribeAsync();
        await Task.Delay(50);
        service.Cancel();
        var result = await stopTask.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(VoiceInputResultStatus.Cancelled, result.Status);
        Assert.Equal(VoiceInputPhase.Idle, service.Phase);
    }

    [Fact]
    public async Task WhisperTranscriberTruthfullyRejectsUnsupportedCudaAndDoesNotPrepareModel()
    {
        var store = new FakeSpeechModelStore();
        using var transcriber = new WhisperSpeechTranscriber(store, device: "cuda");

        Assert.False(transcriber.IsAvailable(out var error));
        Assert.Contains("CUDA", error, StringComparison.OrdinalIgnoreCase);
        await transcriber.PrepareAsync(CancellationToken.None);
        Assert.Equal(0, store.EnsureCalls);
    }

    [Fact]
    public async Task WhisperTranscriberDoesNotDownloadWhenAutomaticDownloadDisabled()
    {
        var store = new FakeSpeechModelStore();
        using var transcriber = new WhisperSpeechTranscriber(store, modelDownloadAllowed: false);

        await transcriber.PrepareAsync(CancellationToken.None);

        Assert.Equal(0, store.EnsureCalls);
        Assert.False(transcriber.IsAvailable(out _));
    }

    [Fact]
    public async Task WhisperTranscriberRejectsNon16KhzAudioBeforeLoadingModel()
    {
        var store = new FakeSpeechModelStore { Ready = true };
        using var transcriber = new WhisperSpeechTranscriber(store);

        var result = await transcriber.TranscribeAsync(new float[8000], 8000, CancellationToken.None);

        Assert.Equal(SpeechTranscriptionStatus.Failed, result.Status);
        Assert.Contains("16 kHz", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WhisperTranscriberFailsClosedWhenModelFileIsNotLoadable()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "invalid.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        var store = new FakeSpeechModelStore { Ready = true, ReadyPath = path };
        using var transcriber = new WhisperSpeechTranscriber(store);

        var result = await transcriber.TranscribeAsync(new float[16000], 16000, CancellationToken.None);

        Assert.Equal(SpeechTranscriptionStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    private static byte[] RandomBytes(int size)
    {
        var bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        return bytes;
    }

    private static SpeechRecognitionModelArtifact CreateArtifact(byte[] bytes) =>
        new(
            "test-whisper",
            "test",
            "Test Whisper",
            "test-whisper.bin",
            "https://models.example.test/test-whisper.bin",
            bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());

    private static async Task WaitForSnapshotAsync(SpeechRecognitionModelStore store, SpeechModelDownloadStatus status)
    {
        for (var attempt = 0; attempt < 320; attempt++)
        {
            if (store.Snapshot.Status == status)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Speech model snapshot did not reach " + status + "; current: " + store.Snapshot.Status + " " + store.Snapshot.Message);
    }

    private sealed class StaticSpeechModelHandler(byte[] bytes) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "artas-voice-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class FakeSpeechModelStore : ISpeechRecognitionModelStore
    {
#pragma warning disable CS0067
        public event EventHandler<SpeechModelDownloadSnapshot>? StateChanged;
#pragma warning restore CS0067
        public SpeechModelDownloadSnapshot Snapshot { get; } = new(SpeechModelDownloadStatus.Idle, "test", "Test Whisper", 0, 1, "idle");
        public SpeechRecognitionModelArtifact Artifact { get; } = new("test", "test", "Test Whisper", "test.bin", "https://example.test/test.bin", 1, new string('0', 64));
        public bool Ready { get; set; }
        public string ReadyPath { get; set; } = string.Empty;
        public int EnsureCalls { get; private set; }

        public bool TryGetReadyModelPath(out string path, out string? validationError)
        {
            path = ReadyPath;
            validationError = Ready ? null : "model missing";
            return Ready;
        }

        public bool EnsureStarted(bool userInitiated = false)
        {
            EnsureCalls++;
            return true;
        }

        public void Cancel()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeSpeechTranscriber : ISpeechTranscriber
    {
        public string Name => "fake-whisper";
        public string ModelName => "Fake Whisper";
        public bool Available { get; set; } = true;
        public bool PreparationRunning { get; set; }
        public bool PreparationInProgress => PreparationRunning;
        public bool ModelReady => Available;
        public int PrepareCalls { get; private set; }
        public int TranscribeCalls { get; private set; }
        public float[]? LastSamples { get; private set; }
        public Func<CancellationToken, Task<SpeechTranscriptionResult>>? TranscribeHandler { get; set; }

        public bool IsAvailable(out string? unavailableReason)
        {
            unavailableReason = Available ? null : "model missing";
            return Available;
        }

        public Task PrepareAsync(CancellationToken cancellationToken)
        {
            PrepareCalls++;
            return Task.CompletedTask;
        }

        public Task<SpeechTranscriptionResult> TranscribeAsync(float[] samples, int sampleRate, CancellationToken cancellationToken)
        {
            TranscribeCalls++;
            LastSamples = samples.ToArray();
            return TranscribeHandler?.Invoke(cancellationToken) ?? Task.FromResult(new SpeechTranscriptionResult(SpeechTranscriptionStatus.Transcribed, "который час", Backend: Name));
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task VoiceInputServiceStillDetectsSpeechWhenAutoStopDisabled()
    {
        var backend = new FakeCaptureBackend();
        var transcriber = new FakeSpeechTranscriber();
        using var service = new PlatformVoiceInputService([backend], transcriber, autoStopEnabled: false);

        Assert.True((await service.StartCaptureAsync()).Started);
        backend.Session.DurationSeconds = 1.0;
        backend.Session.EmitLevel(0.05);
        var result = await service.StopAndTranscribeAsync();

        Assert.Equal(VoiceInputResultStatus.Transcribed, result.Status);
        Assert.Equal(1, transcriber.TranscribeCalls);
    }

    [Theory]
    [InlineData("[музыка]")]
    [InlineData("(applause) [смех]!")]
    [InlineData("(upbeat music playing)")]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData("открой папку (background noise)")]
    [InlineData("ДИНАМИЧНАЯ МУЗЫКА")]
    [InlineData("Редактор субтитров А.Синецкая Корректор А.Сухиашвили")]
    [InlineData("Субтитры делал DimaTorzok")]
    [InlineData("Спасибо за просмотр!")]
    [InlineData("Thanks for watching")]
    [InlineData("[музыка] открой папку")]
    [InlineData("открой папку (applause)")]
    [InlineData("!!! ---")]
    [InlineData("да да да")]
    [InlineData("открой папку открой папку открой папку")]
    public void VoiceTranscriptSafetyRejectsClearNonCommandArtifacts(string text)
    {
        Assert.True(VoiceTranscriptSafety.IsClearlyUnusableTranscript(text, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void SpeechRecognitionModelManagerResolvesAutoAndSwitchesManualModel()
    {
        using var directory = new TemporaryDirectory();
        using var manager = new SpeechRecognitionModelManager(
            new HttpClient(),
            directory.Path,
            "auto",
            new AdaptiveHardwareProfile("lite", 2048, 0, 1, true, "test"));

        Assert.Equal("auto", manager.RequestedModelKey);
        Assert.Equal("tiny", manager.EffectiveModelKey);
        Assert.Equal(SpeechRecognitionModelCatalog.Tiny.FileName, manager.Artifact.FileName);

        var selectionChanges = 0;
        manager.SelectionChanged += (_, _) => selectionChanges++;
        Assert.True(manager.TrySetModel("base", out var error));

        Assert.Null(error);
        Assert.Equal("base", manager.RequestedModelKey);
        Assert.Equal("base", manager.EffectiveModelKey);
        Assert.Equal(SpeechRecognitionModelCatalog.Base.FileName, manager.Artifact.FileName);
        Assert.Equal(1, selectionChanges);
    }

    [Theory]
    [InlineData("lite", "tiny")]
    [InlineData("balanced-cpu", "base")]
    [InlineData("balanced-gpu", "base")]
    [InlineData("performance", "base")]
    public void SpeechRecognitionModelManagerAutoUsesCpuTruthfulLatencyTier(string tier, string expected)
    {
        using var directory = new TemporaryDirectory();
        using var manager = new SpeechRecognitionModelManager(
            new HttpClient(),
            directory.Path,
            "auto",
            new AdaptiveHardwareProfile(tier, 4096, 0, 4, false, "test"));

        Assert.Equal(expected, manager.EffectiveModelKey);
    }

    [Fact]
    public void SpeechRecognitionModelManagerAutoCanReuseEffectiveModelWithoutReloadingIt()
    {
        using var directory = new TemporaryDirectory();
        using var manager = new SpeechRecognitionModelManager(
            new HttpClient(),
            directory.Path,
            "tiny",
            new AdaptiveHardwareProfile("lite", 2048, 0, 1, true, "test"));

        Assert.True(manager.TrySetModel("auto", out var error));

        Assert.Null(error);
        Assert.Equal("auto", manager.RequestedModelKey);
        Assert.Equal("tiny", manager.EffectiveModelKey);
        Assert.Equal(SpeechRecognitionModelCatalog.Tiny.FileName, manager.Artifact.FileName);
    }

    [Fact]
    public void SpeechRecognitionModelManagerRejectsUnknownModelWithoutSwitching()
    {
        using var directory = new TemporaryDirectory();
        using var manager = new SpeechRecognitionModelManager(
            new HttpClient(),
            directory.Path,
            "base",
            new AdaptiveHardwareProfile("balanced-cpu", 4096, 0, 4, false, "test"));

        Assert.False(manager.TrySetModel("experimental", out var error));

        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Equal("base", manager.RequestedModelKey);
        Assert.Equal("base", manager.EffectiveModelKey);
    }

    [Theory]
    [InlineData("открой папку")]
    [InlineData("создай файл test(1).txt")]
    [InlineData("повтори повтори")]
    [InlineData("включи музыку")]
    [InlineData("создай файл музыка")]
    [InlineData("громкость 10")]
    public void VoiceTranscriptSafetyAllowsOrdinaryCommands(string text)
    {
        Assert.False(VoiceTranscriptSafety.IsClearlyUnusableTranscript(text, out _));
    }

    private sealed class FakeCaptureBackend(float[]? samples = null, bool truncated = false) : IMicrophoneCaptureBackend
    {
        public string Name => "fake-microphone";
        public string ConfiguredDeviceName { get; private set; } = string.Empty;

        public void SetConfiguredDeviceName(string deviceName) => ConfiguredDeviceName = deviceName;
        public bool Available { get; set; } = true;
        public int StartCalls { get; private set; }
        public FakeCaptureSession Session { get; } = new(samples ?? CreateSpeechLikeSamples(), truncated);

        public bool IsAvailable(out string? unavailableReason)
        {
            unavailableReason = Available ? null : "no microphone";
            return Available;
        }

        public IReadOnlyList<AudioInputDeviceInfo> ListInputDevices() => [new("fake", true, false)];

        public Task<IMicrophoneCaptureSession> StartAsync(CancellationToken cancellationToken)
        {
            StartCalls++;
            return Task.FromResult<IMicrophoneCaptureSession>(Session);
        }

        private static float[] CreateSpeechLikeSamples()
        {
            var result = new float[16000];
            for (var index = 0; index < result.Length; index++)
            {
                var activeFrame = (index / 1600) % 2 == 0;
                result[index] = activeFrame ? (float)(Math.Sin(index * 0.11) * 0.05) : 0.001f;
            }

            return result;
        }
    }

    private sealed class FakeCaptureSession(float[] samples, bool truncated) : IMicrophoneCaptureSession
    {
        public event EventHandler<VoiceInputLevelEventArgs>? LevelChanged;
        public double DurationSeconds { get; set; } = 1.0;
        public TimeSpan Duration => TimeSpan.FromSeconds(DurationSeconds);
        public float[] Samples { get; } = samples;
        public bool Cancelled { get; private set; }

        public void EmitLevel(double rms) => LevelChanged?.Invoke(this, new VoiceInputLevelEventArgs(rms, Math.Min(1, rms * 9)));

        public Task<CapturedAudio> StopAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new CapturedAudio(Samples, 16000, truncated));

        public void Cancel() => Cancelled = true;

        public void Dispose()
        {
        }
    }
}
