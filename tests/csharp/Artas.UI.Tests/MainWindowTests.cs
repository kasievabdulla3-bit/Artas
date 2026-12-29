using Artas.AI.Contracts;
using Artas.AI.Runtime;
using Artas.Automation.Contracts;
using Artas.Core.Audio;
using Artas.Core.Assistant;
using Artas.Engine.Services;
using Artas.Engine;
using Artas.Execution.Models;
using Artas.Execution.Customization;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Memory;
using Artas.Infrastructure.Privacy;
using Artas.Infrastructure.Tasks;
using Artas.Infrastructure.Workspace;
using Artas.Presentation.ViewModels;
using Artas.Core.Tools;
using Artas.Core.Configuration;
using Artas.Core.Customization;
using Artas.Core.Hardware;
using Artas.Core.Models;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Routing;
using Artas.Presentation.Services;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SharpHook.Data;
using Xunit;

namespace Artas.UI.Tests;

public sealed class MainWindowTests
{






    [Fact]
    public void SharpHookMapper_MapsValidatedHotkeyKeys()
    {
        Assert.Equal(KeyCode.VcSpace, SharpHookKeyCodeMapper.ToKeyCode(Artas.Core.Hotkeys.HotkeySpec.Parse("ctrl+alt+space")));
        Assert.Equal(KeyCode.VcF9, SharpHookKeyCodeMapper.ToKeyCode(Artas.Core.Hotkeys.HotkeySpec.Parse("f9")));
        Assert.Equal(KeyCode.VcBackQuote, SharpHookKeyCodeMapper.ToKeyCode(Artas.Core.Hotkeys.HotkeySpec.Parse("ctrl+backquote")));
    }


    [Fact]
    public async Task HotkeyRecorder_CapturesAppliesAndPersistsNewShortcut()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var store = new RecordingConfigStore();
        var viewModel = CreateViewModel(configStore: store, globalHotkeyService: hotkeys);

        viewModel.BeginHotkeyCaptureCommand.Execute(null);
        Assert.True(viewModel.IsHotkeyCaptureActive);
        Assert.True(hotkeys.IsPaused);

        viewModel.CaptureHotkeyCommand.Execute(HotkeyCaptureResult.Captured("ctrl+alt+k"));
        Assert.False(viewModel.IsHotkeyCaptureActive);
        Assert.False(hotkeys.IsPaused);
        Assert.True(viewModel.HasHotkeyDraft);
        Assert.Equal("ctrl+alt+k", viewModel.HotkeyDraftText);

        await viewModel.SaveHotkeyCommand.ExecuteAsync(null);

        Assert.Equal("ctrl+alt+k", hotkeys.SpecText);
        Assert.Equal("ctrl+alt+k", store.LastPatch?["hotkey_toggle_window"]?.GetValue<string>());
        Assert.False(viewModel.HasHotkeyDraft);
        Assert.Contains("сохранена", viewModel.HotkeyEditStatus);
    }

    [Fact]
    public void HotkeyRecorder_RejectsPushToTalkConflictAndCancelResumesHook()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var viewModel = CreateViewModel(globalHotkeyService: hotkeys);

        viewModel.BeginHotkeyCaptureCommand.Execute(null);
        viewModel.CaptureHotkeyCommand.Execute(HotkeyCaptureResult.Captured("ctrl+shift+space"));

        Assert.True(viewModel.IsHotkeyCaptureActive);
        Assert.True(hotkeys.IsPaused);
        Assert.False(viewModel.HasHotkeyDraft);
        Assert.Contains("голосовому вводу", viewModel.HotkeyEditStatus);

        viewModel.CancelHotkeyEditCommand.Execute(null);

        Assert.False(viewModel.IsHotkeyCaptureActive);
        Assert.False(hotkeys.IsPaused);
    }

    [Fact]
    public async Task PushToTalkHotkeyUpdateRejectedDuringVoiceActivity()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var voiceInput = new FakeVoiceInputService();
        var viewModel = CreateViewModel(globalHotkeyService: hotkeys, voiceInputService: voiceInput);
        await viewModel.BeginPushToTalkAsync();

        var updated = await viewModel.SetPushToTalkHotkeyAsync("ctrl+shift+p");

        Assert.False(updated);
        Assert.Equal("ctrl+shift+space", hotkeys.PushToTalkSpecText);
        Assert.Contains("во время записи", viewModel.HotkeyEditStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PushToTalkHotkeyUpdateAppliesAndPersistsNewShortcut()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var store = new RecordingConfigStore();
        var viewModel = CreateViewModel(configStore: store, globalHotkeyService: hotkeys);

        var updated = await viewModel.SetPushToTalkHotkeyAsync("ctrl+shift+p");

        Assert.True(updated);
        Assert.Equal("ctrl+shift+p", hotkeys.PushToTalkSpecText);
        Assert.Equal("ctrl+shift+p", viewModel.PushToTalkHotkeyText);
        Assert.Equal("ctrl+shift+p", store.LastPatch?["hotkey_push_to_talk"]?.GetValue<string>());
    }

    [Fact]
    public async Task PushToTalkHotkeyUpdateRejectsToggleConflictBeforeApplying()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var viewModel = CreateViewModel(globalHotkeyService: hotkeys);

        var updated = await viewModel.SetPushToTalkHotkeyAsync("ctrl+alt+space");

        Assert.False(updated);
        Assert.Equal("ctrl+shift+space", hotkeys.PushToTalkSpecText);
        Assert.Contains("конфликтует", viewModel.HotkeyEditStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HotkeySaveFailure_RollsBackRuntimeShortcut()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), globalHotkeyService: hotkeys);
        viewModel.BeginHotkeyCaptureCommand.Execute(null);
        viewModel.CaptureHotkeyCommand.Execute(HotkeyCaptureResult.Captured("ctrl+alt+k"));

        await viewModel.SaveHotkeyCommand.ExecuteAsync(null);

        Assert.Equal("ctrl+alt+space", hotkeys.SpecText);
        Assert.Contains("Не удалось сохранить", viewModel.HotkeyEditStatus);
    }

    [Fact]
    public async Task ViewModel_ExecutesTrustedDeterministicCommand()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var viewModel = CreateViewModel();
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создай папку alpha затем создай файл alpha/notes.txt с текстом hello";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(rootPath, "alpha/notes.txt")));
            Assert.Contains("2/2", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_CustomCommandPrecedesDeterministicRouteWithoutMutation()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-custom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var storePath = Path.Combine(rootPath, "custom_commands.json");
            await File.WriteAllTextAsync(storePath, """
                [
                  {
                    "triggers": ["создай папку alpha"],
                    "actions": [{ "tool": "get_datetime", "args": {} }],
                    "reply": "custom safe reply"
                  }
                ]
                """);
            var customService = new CustomCommandService(storePath, new ToolDispatcher([new GetDateTimeToolAction()]));
            var viewModel = CreateViewModel(additionalActions: [new GetDateTimeToolAction()], customCommandService: customService);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создай папку alpha";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Contains("custom safe reply", viewModel.Transcript, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "alpha")));
            Assert.DoesNotContain("create_folder", viewModel.Transcript, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ClockCommandSpeaksTheTimeAndShowsItOnce()
    {
        var speech = new FakeSpeechService();
        var vm = CreateViewModel(additionalActions: [new GetDateTimeToolAction()], textToSpeechService: speech);
        vm.DraftCommand = "Сколько времени?";
        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.Equal(1, speech.Calls);
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", speech.LastText);
        Assert.Equal(2, vm.Transcript.Split(speech.LastText, StringSplitOptions.None).Length);
    }

    [Fact]
    public async Task CommandsSpeakOnceAfterVerifiedSuccessWithoutSpeakingPaths()
    {
        var directory = Directory.CreateTempSubdirectory("artas-status-");
        try
        {
            var speech = new FakeSpeechService();
            var vm = CreateViewModel(textToSpeechService: speech);
            vm.TrustedRootPath = directory.FullName;
            vm.DraftCommand = "создай папку private-example";
            await vm.SubmitCommand.ExecuteAsync(null);
            Assert.True(Directory.Exists(Path.Combine(directory.FullName,"private-example")),vm.Transcript);
            Assert.Equal(1,speech.Calls);
            Assert.Equal("Сэр, папка создана.",speech.LastText);
            vm.SetTextResponseSpeechEnabled(false);
            vm.DraftCommand = "создай папку silent";
            await vm.SubmitCommand.ExecuteAsync(null);
            Assert.Equal(1,speech.Calls);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ViewModel_SpeakTextCommandUsesLocalSpeechBackend()
    {
        var speech = new FakeSpeechService();
        var viewModel = CreateViewModel(additionalActions: [new SpeakTextToolAction(speech)]);
        viewModel.DraftCommand = "озвучь проверка голоса";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(1, speech.Calls);
        Assert.Equal("проверка голоса", speech.LastText);
        Assert.Contains("Speech synthesis request completed", viewModel.Transcript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModel_RequiresAndUsesExactConfirmation()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-confirm-" + Guid.NewGuid().ToString("N"));
        var changedRootPath = Path.Combine(Path.GetTempPath(), "artas-ui-confirm-changed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        Directory.CreateDirectory(changedRootPath);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(rootPath, "memory.json"));
            memory.RememberFact("test key", "test value");
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "очисти локальную память";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Single(memory.Load().Facts);
            Assert.NotNull(viewModel.OperatorConfirmation);
            Assert.Equal(OperatorConfirmationActionKind.MemoryClear, viewModel.OperatorConfirmation!.ActionKind);
            Assert.Equal(OperatorConfirmationOrigin.DirectCommand, viewModel.OperatorConfirmation.Origin);
            Assert.Equal(viewModel.ConfirmationText, viewModel.OperatorConfirmation.ExactTextFallback);
            Assert.True(viewModel.OperatorConfirmation.FileMutation);
            Assert.False(viewModel.OperatorConfirmation.AdditionalExactConfirmationsPossible);

            viewModel.TrustedRootPath = changedRootPath;
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.Null(viewModel.OperatorConfirmation);
            Assert.Empty(memory.Load().Facts);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(changedRootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_DirectFileCreationExecutesWithoutConfirmation()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-direct-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var viewModel = CreateViewModel();
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создай файл app.js с текстом alert(1)";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.Null(viewModel.OperatorConfirmation);
            Assert.Equal("alert(1)", await File.ReadAllTextAsync(Path.Combine(rootPath, "app.js")));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_VoiceTranscriptionEntersExactSafetyPipeline()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-voice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            const string command = "очисти локальную память";
            var memory = new JsonLocalMemoryStore(Path.Combine(rootPath, "memory.json"));
            memory.RememberFact("test key", "test value");
            var voice = new FakeVoiceInputService
            {
                NextResult = new VoiceInputResult(VoiceInputResultStatus.Transcribed, "ok", command, "fake", TimeSpan.FromSeconds(1)),
            };
            var viewModel = CreateViewModel(memoryStore: memory, voiceInputService: voice);
            viewModel.TrustedRootPath = rootPath;

            await viewModel.BeginPushToTalkAsync();
            await viewModel.EndPushToTalkAsync();

            Assert.Equal(1, voice.StartCalls);
            Assert.Equal(1, voice.StopCalls);
            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Single(memory.Load().Facts);
            Assert.Contains("> " + command, viewModel.Transcript, StringComparison.Ordinal);
            Assert.DoesNotContain("Голосовая команда: " + command, viewModel.Transcript, StringComparison.Ordinal);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.Empty(memory.Load().Facts);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_QuickPushToTalkReleaseIsSerializedAndDoesNotLeaveRecordingActive()
    {
        var voice = new FakeVoiceInputService
        {
            NextResult = new VoiceInputResult(VoiceInputResultStatus.TooShort, "too short"),
        };
        var viewModel = CreateViewModel(voiceInputService: voice);

        var begin = viewModel.BeginPushToTalkAsync();
        var end = viewModel.EndPushToTalkAsync();
        await Task.WhenAll(begin, end);

        Assert.Equal(1, voice.StartCalls);
        Assert.Equal(1, voice.StopCalls);
        Assert.False(voice.HasVoiceActivity);
        Assert.False(viewModel.HasVoiceInputActivity);
    }

    [Fact]
    public async Task ViewModel_StopCancelsActiveVoiceCapture()
    {
        var voice = new FakeVoiceInputService();
        var viewModel = CreateViewModel(voiceInputService: voice);

        await viewModel.BeginPushToTalkAsync();
        Assert.True(viewModel.StopCommand.CanExecute(null));
        viewModel.StopCommand.Execute(null);

        Assert.Equal(1, voice.CancelCalls);
        Assert.False(voice.HasVoiceActivity);
    }

    [Fact]
    public void ViewModel_DisablingVoiceInputDisablesPushToTalkHookCapture()
    {
        var hotkeys = new FakeGlobalHotkeyService { IsRunning = true };
        var voice = new FakeVoiceInputService();
        var speechModels = new FakeSpeechRecognitionModelStore();
        var viewModel = CreateViewModel(globalHotkeyService: hotkeys, voiceInputService: voice, speechModelStore: speechModels);

        viewModel.SetVoiceInputEnabled(false);

        Assert.False(voice.IsEnabled);
        Assert.False(hotkeys.PushToTalkEnabled);
        Assert.Equal(1, speechModels.CancelCalls);
    }

    [Fact]
    public async Task ViewModel_SpeechModelSelectionSwitchesAndPersistsRequestedKey()
    {
        var store = new RecordingConfigStore();
        var selection = new FakeSpeechRecognitionModelSelection();
        var viewModel = CreateViewModel(configStore: store, speechModelSelection: selection);

        Assert.True(await viewModel.SetSpeechRecognitionModelAsync("auto"));
        await WaitUntilAsync(() => store.LastPatch?["stt_model"]?.GetValue<string>() == "auto", "speech model selection was not persisted");

        Assert.Equal("auto", viewModel.SelectedSpeechModelKey);
        Assert.Equal("tiny", viewModel.EffectiveSpeechModelKey);
        Assert.Equal("auto", store.LastPatch?["stt_model"]?.GetValue<string>());
    }

    [Fact]
    public async Task ViewModel_InvalidSpeechModelSelectionDoesNotPersistOrSwitch()
    {
        var store = new RecordingConfigStore();
        var selection = new FakeSpeechRecognitionModelSelection();
        var viewModel = CreateViewModel(configStore: store, speechModelSelection: selection);

        Assert.False(await viewModel.SetSpeechRecognitionModelAsync("experimental"));

        Assert.Equal(0, selection.SuccessfulSwitches);
        Assert.Null(store.LastPatch);
        Assert.Equal("tiny", viewModel.SelectedSpeechModelKey);
    }

    [Fact]
    public async Task ViewModel_SpeechModelSelectionIsBlockedDuringVoiceActivity()
    {
        var selection = new FakeSpeechRecognitionModelSelection();
        var voice = new FakeVoiceInputService();
        var viewModel = CreateViewModel(voiceInputService: voice, speechModelSelection: selection);
        await viewModel.BeginPushToTalkAsync();

        Assert.False(await viewModel.SetSpeechRecognitionModelAsync("small"));

        Assert.Equal(0, selection.Calls);
        Assert.Equal("tiny", viewModel.SelectedSpeechModelKey);
    }

    [Fact]
    public void ViewModel_StopCancelsVoiceModelDownload()
    {
        var speechModels = new FakeSpeechRecognitionModelStore();
        var viewModel = CreateViewModel(speechModelStore: speechModels);
        speechModels.SetSnapshot(new SpeechModelDownloadSnapshot(SpeechModelDownloadStatus.Running, "test", "Test Whisper", 10, 100, "downloading"));

        Assert.True(viewModel.IsVoiceModelPreparing);
        Assert.True(viewModel.StopCommand.CanExecute(null));
        viewModel.StopCommand.Execute(null);

        Assert.Equal(1, speechModels.CancelCalls);
    }

    [Fact]
    public async Task ViewModel_TextAnswerUsesConfiguredSpeechService()
    {
        var provider = new FakeReasoningProvider("голосовой ответ");
        var speech = new FakeSpeechService();
        var viewModel = CreateViewModel(provider, textToSpeechService: speech);
        viewModel.DraftCommand = "объясни квантовую запутанность простыми словами";

        await viewModel.SubmitCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => speech.Calls == 1, "text answer was not spoken");

        Assert.Equal("голосовой ответ", speech.LastText);
    }

    [Fact]
    public async Task ViewModel_StopInterruptsOngoingTextSpeech()
    {
        var provider = new FakeReasoningProvider("длинный голосовой ответ");
        var speech = new BlockingSpeechService();
        var viewModel = CreateViewModel(provider, textToSpeechService: speech);
        viewModel.DraftCommand = "объясни квантовую запутанность простыми словами";

        await viewModel.SubmitCommand.ExecuteAsync(null);
        await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => viewModel.StopCommand.CanExecute(null), "speech playback did not expose a stop target");

        viewModel.StopCommand.Execute(null);
        await WaitUntilAsync(() => speech.InterruptCalled && !speech.HasPendingOrActiveSpeech, "speech playback was not interrupted");

        Assert.True(speech.InterruptCalled);
    }

    [Fact]
    public async Task ViewModel_TestSpeechCanBeStopped()
    {
        var speech = new BlockingSpeechService();
        var viewModel = CreateViewModel(textToSpeechService: speech);

        var testSpeech = viewModel.TestSpeechBackendAsync();
        await speech.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => viewModel.StopCommand.CanExecute(null) && viewModel.HasSpeechActivity, "test speech did not expose a stop target");

        viewModel.StopCommand.Execute(null);
        var result = await testSpeech;

        Assert.True(speech.InterruptCalled);
        Assert.Equal(SpeechSynthesisStatus.Cancelled, result?.Status);
        await WaitUntilAsync(() => !viewModel.HasSpeechActivity, "speech activity did not clear");
    }

    [Fact]
    public async Task ViewModel_DisabledTextSpeechDoesNotUseSpeechService()
    {
        var provider = new FakeReasoningProvider("голосовой ответ");
        var speech = new FakeSpeechService();
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["tts_speak_text"] = false;
        var viewModel = CreateViewModel(provider, configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []), textToSpeechService: speech);
        viewModel.DraftCommand = "объясни квантовую запутанность простыми словами";

        await viewModel.SubmitCommand.ExecuteAsync(null);
        await Task.Delay(100);

        Assert.Equal(0, speech.Calls);
    }

    [Fact]
    public async Task ViewModel_SpeechOutputTogglePersistsAndDisablesService()
    {
        var store = new RecordingConfigStore();
        var speech = new FakeSpeechService();
        var viewModel = CreateViewModel(configStore: store, textToSpeechService: speech);

        viewModel.SetSpeechOutputEnabled(false);
        await WaitUntilAsync(() => store.LastPatch?.ContainsKey("tts_enabled") == true, "speech output setting was not persisted");

        Assert.False(speech.IsEnabled);
        Assert.False(viewModel.IsSpeechOutputEnabled);
        Assert.False(store.LastPatch?["tts_enabled"]?.GetValue<bool>());
        Assert.Contains("Голосовое озвучивание выключено", viewModel.StatusText);
    }

    [Fact]
    public async Task ViewModel_SpeechSettingsSaveFailureIsHonestButRuntimeStateApplies()
    {
        var speech = new FakeSpeechService();
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), textToSpeechService: speech);

        viewModel.SetSpeechOutputEnabled(false);
        await WaitUntilAsync(() => viewModel.StatusText.Contains("сохранить конфигурацию не удалось", StringComparison.Ordinal), "speech settings save failure was not disclosed");

        Assert.False(speech.IsEnabled);
        Assert.False(viewModel.IsSpeechOutputEnabled);
    }

    [Fact]
    public async Task ViewModel_SpeechResponseToggleAndRatePersist()
    {
        var store = new RecordingConfigStore();
        var viewModel = CreateViewModel(configStore: store, textToSpeechService: new FakeSpeechService());

        viewModel.SetTextResponseSpeechEnabled(false);
        await WaitUntilAsync(() => store.LastPatch?.ContainsKey("tts_speak_text") == true, "text speech setting was not persisted");
        Assert.False(store.LastPatch?["tts_speak_text"]?.GetValue<bool>());

        viewModel.SetSpeechRate(4);
        await WaitUntilAsync(() => store.LastPatch?.ContainsKey("tts_rate") == true, "speech rate was not persisted");
        Assert.Equal(4, store.LastPatch?["tts_rate"]?.GetValue<int>());
        Assert.Equal(4, viewModel.SpeechRate);
    }

    [Fact]
    public async Task ViewModel_PiperSpeechConfigurationPersistsAtomicallyAndRequiresAbsolutePaths()
    {
        var store = new RecordingConfigStore();
        var viewModel = CreateViewModel(configStore: store, textToSpeechService: new FakeSpeechService());

        Assert.False(viewModel.SetPiperSpeechConfiguration("relative-piper", "/tmp/voice.onnx"));
        Assert.Null(store.LastPatch);

        var executable = OperatingSystem.IsWindows() ? "C:\\piper\\piper.exe" : "/tmp/piper";
        var model = OperatingSystem.IsWindows() ? "C:\\piper\\voice.onnx" : "/tmp/voice.onnx";
        Assert.True(viewModel.SetPiperSpeechConfiguration(executable, model));
        await WaitUntilAsync(() => store.LastPatch?.ContainsKey("tts_piper_path") == true, "Piper speech settings were not persisted");

        Assert.Equal(executable, viewModel.PiperExecutablePath);
        Assert.Equal(model, viewModel.PiperVoiceModelPath);
        Assert.Equal(executable, store.LastPatch?["tts_piper_path"]?.GetValue<string>());
        Assert.Equal(model, store.LastPatch?["tts_piper_model"]?.GetValue<string>());
        Assert.Contains("без перезапуска", viewModel.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModel_PiperRuntimeConfigurationFailureDoesNotPersistOrMutateSelection()
    {
        var store = new RecordingConfigStore();
        var speech = new FakeSpeechService { NextConfigurationResult = new PiperSpeechConfigurationResult(false, "voice model missing") };
        var viewModel = CreateViewModel(configStore: store, textToSpeechService: speech);

        Assert.False(viewModel.SetPiperSpeechConfiguration(@"C:\piper\piper.exe", @"C:\piper\voice.onnx"));

        Assert.Equal(string.Empty, viewModel.PiperExecutablePath);
        Assert.Equal(string.Empty, viewModel.PiperVoiceModelPath);
        Assert.Null(store.LastPatch);
        Assert.Null(speech.ConfiguredPiperExecutable);
        Assert.Contains("voice model missing", viewModel.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModel_PiperVoiceLibraryImportSelectAndRemoveProtectsActiveVoice()
    {
        var store = new RecordingConfigStore();
        var speech = new FakeSpeechService();
        var library = new FakePiperVoiceLibrary();
        var viewModel = CreateViewModel(configStore: store, textToSpeechService: speech, piperVoiceLibrary: library);
        var executable = OperatingSystem.IsWindows() ? "C:\\piper\\piper.exe" : "/tmp/piper";
        var initialModel = OperatingSystem.IsWindows() ? "C:\\piper\\initial.onnx" : "/tmp/initial.onnx";
        var libraryModel = OperatingSystem.IsWindows() ? "C:\\voices\\voice.onnx" : "/tmp/voices/voice.onnx";
        Assert.True(viewModel.SetPiperSpeechConfiguration(executable, initialModel));

        Assert.True(await viewModel.ImportPiperVoiceAsync("Мой голос", libraryModel));
        var profile = Assert.Single(viewModel.PiperVoiceProfiles);
        Assert.Equal("Мой голос", profile.DisplayName);

        Assert.True(viewModel.SelectPiperVoiceProfile(profile.Id));
        Assert.Equal(libraryModel, viewModel.PiperVoiceModelPath);
        Assert.Equal(libraryModel, speech.ConfiguredPiperModel);
        Assert.False(await viewModel.RemovePiperVoiceProfileAsync(profile.Id));
        Assert.Single(viewModel.PiperVoiceProfiles);

        Assert.True(viewModel.SetPiperSpeechConfiguration(string.Empty, string.Empty));
        Assert.True(await viewModel.RemovePiperVoiceProfileAsync(profile.Id));
        Assert.Empty(viewModel.PiperVoiceProfiles);
        await WaitUntilAsync(() => store.LastPatch?.ContainsKey("tts_piper_model") == true, "Piper voice selection was not persisted");
    }

    [Fact]
    public async Task ViewModel_UsesConfiguredReasoningProviderWithoutTrustedRoot()
    {
        var provider = new FakeReasoningProvider();
        var viewModel = CreateViewModel(provider);
        viewModel.DraftCommand = "объясни квантовую запутанность простыми словами";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.StartsWith(ArtasAssistantPersona.Prompt, provider.LastPrompt, StringComparison.Ordinal);
        Assert.EndsWith("объясни квантовую запутанность простыми словами", provider.LastPrompt, StringComparison.Ordinal);
        Assert.Contains("не предлагай открыть cmd/PowerShell", provider.LastPrompt, StringComparison.Ordinal);
        Assert.Contains("тестовый ответ", viewModel.Transcript);
        Assert.Contains("DeepSeek", viewModel.StatusText);
    }

    [Fact]
    public void ApiOnlyToggle_IsRuntimeOnlyAndHonestAboutMissingKey()
    {
        var runtime = new RuntimeReasoningSettings(new JsonObject());
        var store = new RecordingConfigStore();
        var viewModel = CreateViewModel(
            new FakeReasoningProvider(),
            credentialProvider: new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider(),
            configStore: store,
            privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
            runtimeReasoningSettings: runtime);

        Assert.False(viewModel.IsApiOnlyEnabled);
        Assert.Equal("API", viewModel.ApiOnlyToggleText);

        viewModel.ToggleApiOnlyCommand.Execute(null);

        Assert.True(viewModel.IsApiOnlyEnabled);
        Assert.True(runtime.ApiOnlyEnabled);
        Assert.Equal("API · вкл", viewModel.ApiOnlyToggleText);
        Assert.Contains("API-ключ DeepSeek не найден", viewModel.StatusText);
        Assert.Null(store.LastPatch);

        viewModel.ToggleApiOnlyCommand.Execute(null);

        Assert.False(viewModel.IsApiOnlyEnabled);
        Assert.False(runtime.ApiOnlyEnabled);
        Assert.Contains("Гибридный режим", viewModel.StatusText);
    }

    [Fact]
    public void OperatorRouteState_TracksSessionApiOnlyWithoutClaimingEvaluation()
    {
        var runtime = new RuntimeReasoningSettings(new JsonObject());
        var viewModel = CreateViewModel(
            new FakeReasoningProvider(),
            credentialProvider: new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider(),
            privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
            runtimeReasoningSettings: runtime,
            operatorRouteStateStore: new OperatorRouteStateStore());

        Assert.Equal(OperatorEffectiveRouteKind.NotEvaluated, viewModel.OperatorRouteState.EffectiveRoute);
        Assert.Equal(OperatorReasoningProviderClass.Hybrid, viewModel.OperatorRouteState.SelectedProviderClass);
        Assert.Equal(OperatorOutboundPrivacyStateKind.NotEvaluated, viewModel.OperatorRouteState.OutboundState);
        Assert.False(viewModel.OperatorRouteState.SessionApiOnlyActive);
        Assert.True(viewModel.OperatorRouteState.DeepSeekEnabled);
        Assert.False(viewModel.OperatorRouteState.DeepSeekCredentialAvailable);

        viewModel.ToggleApiOnlyCommand.Execute(null);

        Assert.Equal(OperatorReasoningProviderClass.DeepSeekApi, viewModel.OperatorRouteState.SelectedProviderClass);
        Assert.Equal(OperatorReasoningProviderClass.None, viewModel.OperatorRouteState.EffectiveProviderClass);
        Assert.Equal(OperatorEffectiveRouteKind.NotEvaluated, viewModel.OperatorRouteState.EffectiveRoute);
        Assert.True(viewModel.OperatorRouteState.SessionApiOnlyActive);
        Assert.Equal(OperatorSessionOverridePersistence.SessionOnly, viewModel.OperatorRouteState.SessionApiOnlyPersistence);
        var card = viewModel.OperatorRouteStateCard ?? throw new InvalidOperationException("Route card is missing.");
        Assert.Equal("не оценён", card.CompactText);
        Assert.Contains("не подтверждено", card.RouteText);
        Assert.Contains("только API на этот запуск", card.ProviderText);
        Assert.Contains("только в этом запуске", card.SessionText);
        Assert.Contains("ещё не оценивалась", card.OutboundText);
    }


    [Fact]
    public void OperatorRouteState_UsesEffectiveNormalizedPrivacyMode()
    {
        var config = new JsonObject { ["privacy_mode"] = "unexpected" };
        var gateway = PrivacyGateway.FromConfig(config);
        var viewModel = CreateViewModel(
            new FakeReasoningProvider(),
            configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, config, []),
            privacyGateway: gateway,
            operatorRouteStateStore: new OperatorRouteStateStore());

        Assert.Equal(OperatorPrivacyModeKind.LocalOnly, viewModel.OperatorRouteState.PrivacyMode);
        Assert.Equal("local_only", viewModel.SelectedPrivacyMode.Value);
        Assert.Equal("local_only", gateway.Mode);
    }

    [Fact]
    public async Task ApiOnlyModeUsesDeterministicComputerWorkWithoutCloudPlan()
    {
        var runtime = new RuntimeReasoningSettings(new JsonObject());
        var credential = new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider();
        Assert.True(credential.TrySetSessionApiKey("k12345678901234567890", out _));
        var provider = new FakeReasoningProvider();
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-api-deterministic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var viewModel = CreateViewModel(
                provider,
                autonomous: true,
                credentialProvider: credential,
                privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
                runtimeReasoningSettings: runtime);
            viewModel.TrustedRootPath = rootPath;

            viewModel.ToggleApiOnlyCommand.Execute(null);
            viewModel.DraftCommand = "создай папку alpha";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Equal(0, provider.RequestCount);
            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(Directory.Exists(Path.Combine(rootPath, "alpha")));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ApiOnlyModeWithoutKeyBlocksBeforeReasoningWithoutSilentLocalFallback()
    {
        var provider = new FakeReasoningProvider();
        var viewModel = CreateViewModel(
            provider,
            credentialProvider: new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider(),
            privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
            runtimeReasoningSettings: new RuntimeReasoningSettings(new JsonObject()));

        viewModel.ToggleApiOnlyCommand.Execute(null);
        viewModel.DraftCommand = "объясни квантовую запутанность";
        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(0, provider.RequestCount);
        Assert.Contains("Локальный fallback отключён", viewModel.Transcript);
    }

    [Fact]
    public async Task ApiOnlyModeKeepsExplicitMemoryCommandsLocalWithoutCloudPrompt()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-api-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var provider = new FakeReasoningProvider();
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            var viewModel = CreateViewModel(
                provider,
                memoryStore: memory,
                privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
                runtimeReasoningSettings: new RuntimeReasoningSettings(new JsonObject()));

            viewModel.ToggleApiOnlyCommand.Execute(null);
            viewModel.DraftCommand = "запомни любимый редактор: Rider";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Equal(0, provider.RequestCount);
            Assert.Equal("Rider", memory.Load().Facts["любимый редактор"].Value);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ApiOnlyModeKeepsExactProcessTerminationLocalWithoutCloudPrompt()
    {
        var provider = new FakeReasoningProvider();
        var process = new Artas.Automation.Contracts.ProcessIdentity(4321, 123456789, "testapp", 1000, 1, "S");
        var controller = new FakeProcessController(process);
        var viewModel = CreateViewModel(
            provider,
            privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
            runtimeReasoningSettings: new RuntimeReasoningSettings(new JsonObject()),
            processController: controller);

        viewModel.ToggleApiOnlyCommand.Execute(null);
        viewModel.DraftCommand = "заверши процесс testapp";
        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(0, provider.RequestCount);
        Assert.False(viewModel.IsConfirmationRequired);
        Assert.Equal(process, controller.Terminated);
    }

    [Fact]
    public async Task ApiOnlyModeKeepsUnavailableProcessTerminationLocalWithoutCloudPromptOrApproval()
    {
        var provider = new FakeReasoningProvider();
        var process = new Artas.Automation.Contracts.ProcessIdentity(4321, 123456789, "testapp", 1000, 1, "S");
        var viewModel = CreateViewModel(
            provider,
            privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
            runtimeReasoningSettings: new RuntimeReasoningSettings(new JsonObject()),
            processController: new FakeProcessController(process) { IsProcessControlAvailable = false });

        viewModel.ToggleApiOnlyCommand.Execute(null);
        viewModel.DraftCommand = "заверши процесс testapp";
        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(0, provider.RequestCount);
        Assert.False(viewModel.IsConfirmationRequired);
        Assert.Contains("unavailable", viewModel.StatusText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApiOnlyModeKeepsResearchReportWorkflowOnItsOnlyImplementedRoute()
    {
        var credential = new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider();
        Assert.True(credential.TrySetSessionApiKey("k12345678901234567890", out _));
        var provider = new FakeReasoningProvider();
        var reportTool = new FakeToolAction("compile_research_report");
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-api-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var viewModel = CreateViewModel(
                provider,
                credentialProvider: credential,
                privacyGateway: new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
                runtimeReasoningSettings: new RuntimeReasoningSettings(new JsonObject()),
                additionalActions: [reportTool]);
            viewModel.TrustedRootPath = rootPath;

            viewModel.ToggleApiOnlyCommand.Execute(null);
            viewModel.DraftCommand = "подготовь отчёт о квантовых сетях";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Equal(0, provider.RequestCount);
            Assert.Equal(1, reportTool.ExecuteCount);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ApiOnlyModeDoesNotAlterAlreadyConfirmedDeterministicContinuation()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-api-continuation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(rootPath, "memory.json"));
            memory.RememberFact("test key", "test value");
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "очисти локальную память";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsConfirmationRequired);

            viewModel.ToggleApiOnlyCommand.Execute(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.Empty(memory.Load().Facts);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_InjectsRelevantMemoryAsBoundedUntrustedContext()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("Любимый редактор", "Rider");
            var provider = new FakeReasoningProvider();
            var viewModel = CreateViewModel(provider, memoryStore: memory);
            viewModel.DraftCommand = "какой редактор мне нравится";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(provider.LastContainsMemoryContext);
            Assert.Contains("<untrusted_memory>", provider.LastPrompt);
            Assert.Contains("Любимый редактор", provider.LastPrompt);
            Assert.Contains("Rider", provider.LastPrompt);
            Assert.Contains("Текущий запрос пользователя", provider.LastPrompt);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryIncognito_DisablesAutomaticRecallButKeepsExplicitMemoryCommands()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-incognito-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("Любимый редактор", "Rider");
            var provider = new FakeReasoningProvider();
            var viewModel = CreateViewModel(provider, memoryStore: memory);

            viewModel.ToggleMemoryIncognitoCommand.Execute(null);

            Assert.True(viewModel.IsMemoryIncognitoEnabled);
            Assert.Equal("Инкогнито · вкл", viewModel.MemoryIncognitoToggleText);
            Assert.Contains("до перезапуска", viewModel.StatusText);
            viewModel.DraftCommand = "какой редактор мне нравится";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.False(provider.LastContainsMemoryContext);
            Assert.DoesNotContain("<untrusted_memory>", provider.LastPrompt);
            Assert.DoesNotContain("Rider", provider.LastPrompt);

            viewModel.DraftCommand = "запомни второй редактор: Zed";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.Equal("Zed", memory.Load().Facts["второй редактор"].Value);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_LoadsEditsAndPreservesDirtyDraftOnRefresh()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-panel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("editor", "Rider");
            memory.RememberTask("подготовь alpha", true, 2, "test", ["create_file"]);
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);

            var fact = Assert.Single(viewModel.MemoryFacts);
            var task = Assert.Single(viewModel.MemoryTasks);
            Assert.Equal("editor", fact.Key);
            Assert.Equal("подготовь alpha", task.Objective);
            Assert.Contains("Фактов: 1", viewModel.MemoryStatus);

            fact.DraftValue = "Emacs";
            viewModel.RefreshMemoryCommand.Execute(null);
            fact = Assert.Single(viewModel.MemoryFacts);
            Assert.Equal("Emacs", fact.DraftValue);

            await fact.SaveCommand.ExecuteAsync(null);

            Assert.Equal("Emacs", memory.Load().Facts["editor"].Value);
            Assert.Equal("Факт памяти обновлён.", viewModel.StatusText);
            Assert.False(Assert.Single(viewModel.MemoryFacts).IsDirty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }


    [Fact]
    public void MemoryPanel_ExternalFactChangeDoesNotKeepStaleDirtyDraft()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-external-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("editor", "Rider");
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);
            var fact = Assert.Single(viewModel.MemoryFacts);
            fact.DraftValue = "Emacs";

            memory.RememberFact("editor", "Zed");
            viewModel.RefreshMemoryCommand.Execute(null);

            fact = Assert.Single(viewModel.MemoryFacts);
            Assert.Equal("Zed", fact.DraftValue);
            Assert.False(fact.IsDirty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_RefreshesAfterDeterministicMemoryCommand()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);
            Assert.Empty(viewModel.MemoryFacts);

            viewModel.DraftCommand = "запомни любимый редактор: Rider";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            var fact = Assert.Single(viewModel.MemoryFacts);
            Assert.Equal("любимый редактор", fact.Key);
            Assert.Equal("Rider", fact.Value);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_FactDeletionRequiresExactConfirmation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("editor", "Rider");
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);
            var fact = Assert.Single(viewModel.MemoryFacts);

            await fact.DeleteCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Contains("editor", viewModel.ConfirmationText);
            Assert.NotNull(viewModel.OperatorConfirmation);
            Assert.Equal(OperatorConfirmationKind.MemoryOperation, viewModel.OperatorConfirmation!.Kind);
            Assert.Equal(OperatorConfirmationActionKind.MemoryDelete, viewModel.OperatorConfirmation.ActionKind);
            Assert.Equal(1, viewModel.OperatorConfirmation.AffectedItemCount);
            Assert.True(viewModel.OperatorConfirmation.Irreversible);
            Assert.True(memory.Load().Facts.ContainsKey("editor"));

            fact.DraftValue = "Emacs";
            await fact.SaveCommand.ExecuteAsync(null);
            Assert.Equal("Rider", memory.Load().Facts["editor"].Value);
            Assert.Equal("Сначала завершите текущее подтверждение.", viewModel.StatusText);

            viewModel.CancelConfirmationCommand.Execute(null);
            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(memory.Load().Facts.ContainsKey("editor"));

            await fact.DeleteCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.False(memory.Load().Facts.ContainsKey("editor"));
            Assert.Empty(viewModel.MemoryFacts);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_StaleFactChangeInvalidatesPendingDeletion()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("editor", "Rider");
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);
            var fact = Assert.Single(viewModel.MemoryFacts);
            await fact.DeleteCommand.ExecuteAsync(null);

            memory.RememberFact("editor", "Emacs");
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.Equal("Emacs", memory.Load().Facts["editor"].Value);
            Assert.Contains("изменилась после подтверждения", viewModel.StatusText);
            Assert.False(viewModel.IsConfirmationRequired);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_TaskDeletionRequiresExactConfirmation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-task-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberTask("подготовь alpha", true, 2, "test", ["create_file"]);
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);
            var task = Assert.Single(viewModel.MemoryTasks);

            await task.DeleteCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Contains("подготовь alpha", viewModel.ConfirmationText);
            Assert.Single(memory.Load().Tasks);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.Empty(memory.Load().Tasks);
            Assert.Empty(viewModel.MemoryTasks);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_ClearAllRequiresExactConfirmation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(directory, "memory.json"));
            memory.RememberFact("editor", "Rider");
            memory.RememberTask("подготовь alpha", true, 2, "test", ["create_file"]);
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);

            await viewModel.RequestClearMemoryCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Contains("Фактов: 1", viewModel.ConfirmationText);
            Assert.NotEmpty(memory.Load().Facts);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.Empty(memory.Load().Facts);
            Assert.Empty(memory.Load().Tasks);
            Assert.False(viewModel.IsConfirmationRequired);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MemoryPanel_CorruptMemoryIsDisclosedAndCanBeSafelyReset()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-memory-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "memory.json");
            var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
            await File.WriteAllTextAsync(path, "not-json " + secret);
            var memory = new JsonLocalMemoryStore(path);
            var viewModel = CreateViewModel(memoryStore: memory);
            viewModel.ToggleSettingsCommand.Execute(null);

            Assert.Contains("повреждён", viewModel.MemoryStatus);
            Assert.False(viewModel.ShowMemoryFactsEmpty);

            await viewModel.RequestClearMemoryCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Contains("резервную копию", viewModel.ConfirmationText);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.True(File.Exists(path + ".corrupt-backup"));
            Assert.DoesNotContain(secret, await File.ReadAllTextAsync(path + ".corrupt-backup"));
            Assert.Empty(memory.Load().Facts);
            Assert.False(memory.Load().IsCorrupt);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }


    [Fact]
    public async Task AuditPanel_ClearTaskHistoryRequiresExactConfirmationAndRejectsChanges()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-audit-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var taskPath = Path.Combine(directory, "task_events.jsonl");
            var taskStore = new TaskEventStore(taskPath);
            taskStore.RecordObjective("run1", "подготовь alpha");
            var viewModel = CreateViewModel(taskHistoryStore: taskStore);
            viewModel.ToggleSettingsCommand.Execute(null);
            Assert.Single(viewModel.TaskAuditRuns);

            await viewModel.RequestClearTaskHistoryCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Contains("Резервной копии не будет", viewModel.ConfirmationText);
            Assert.NotNull(viewModel.OperatorConfirmation);
            Assert.Equal(OperatorConfirmationKind.TaskHistoryClear, viewModel.OperatorConfirmation!.Kind);
            Assert.Equal(OperatorConfirmationActionKind.AuditHistoryClear, viewModel.OperatorConfirmation.ActionKind);
            Assert.True(viewModel.OperatorConfirmation.DetailsIncomplete);
            taskStore.RecordFinished("run1", "done", 0, 0, 5);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(File.Exists(taskPath));
            Assert.Contains("изменился", viewModel.StatusText);

            await viewModel.RequestClearTaskHistoryCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(File.Exists(taskPath));
            Assert.Empty(viewModel.TaskAuditRuns);
            Assert.Contains("очищен", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AuditPanel_DisclosesMalformedJournalLines()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-audit-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var taskPath = Path.Combine(directory, "task_events.jsonl");
            File.WriteAllText(taskPath, "not-json\n");
            var taskStore = new TaskEventStore(taskPath);
            var viewModel = CreateViewModel(taskHistoryStore: taskStore);

            viewModel.ToggleSettingsCommand.Execute(null);

            Assert.Contains("Повреждённых строк журнала задач пропущено: 1", viewModel.AuditStatus);
            Assert.Contains("Повреждённых строк журнала задач пропущено: 1", viewModel.AuditHealthStatus);
            Assert.False(viewModel.ShowTaskAuditEmpty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PrivacyAuditPresentation_LegacyUnknownDegradedEmptyAndUnavailableStatesAreDistinct()
    {
        var legacy = new PrivacyAuditEvent(
            DateTimeOffset.FromUnixTimeMilliseconds(1700000000000),
            false,
            "deepseek",
            "chat",
            "local_only",
            20,
            0,
            [],
            0,
            "privacy mode local_only запрещает внешние AI-запросы",
            "abc");
        var blocked = OperatorPrivacyAuditProjector.Project(new PrivacyAuditSnapshot([legacy], 0, false), 10);

        Assert.Equal(OperatorPrivacyAuditState.Available, blocked.State);
        var blockedEvent = Assert.Single(blocked.Events);
        Assert.Equal(OperatorPrivacyEventDecision.Blocked, blockedEvent.Decision);
        Assert.Equal(OperatorPrivacyEventSeverity.Warning, blockedEvent.Severity);
        Assert.Equal(OperatorPrivacyEventKind.AiReasoning, blockedEvent.Kind);
        Assert.Equal(OperatorPrivacyDataClass.Unknown, blockedEvent.DataClass);
        Assert.True(blockedEvent.ContextMetadataUnavailable);
        Assert.True(blockedEvent.CorrelationUnavailable);
        Assert.Null(blockedEvent.RunId);
        Assert.Null(blockedEvent.WasMinimized);
        Assert.NotNull(blockedEvent.RecoveryHint);
        Assert.Contains("локальный маршрут", blockedEvent.RecoveryHint);
        var blockedItem = new OperatorPrivacyAuditEventItemViewModel(blockedEvent);
        Assert.Equal("заблокировано", blockedItem.DecisionText);
        Assert.True(blockedItem.IsWarning);
        Assert.False(blockedItem.IsError);
        Assert.Equal("тип данных неизвестен", blockedItem.DataText);
        Assert.True(blockedItem.ShowTextFallback);
        Assert.Contains("состав контекста неизвестен", blockedItem.TruthMetaText);
        Assert.Contains("локальный маршрут", blockedItem.RecoveryHint);

        var degraded = OperatorPrivacyAuditProjector.Project(new PrivacyAuditSnapshot([legacy, legacy], 1, false, Truncated: true, RetentionTruncated: true, RetentionMarkerCount: 1), 1);
        Assert.Equal(OperatorPrivacyAuditState.Degraded, degraded.State);
        Assert.True(degraded.Truncated);
        Assert.True(degraded.RetentionTruncated);
        Assert.Equal(1, degraded.RetentionMarkerCount);
        Assert.True(degraded.HasMore);
        Assert.Equal(1, degraded.InvalidLines);
        Assert.Single(degraded.Events);
        var degradedSummary = new OperatorPrivacyAuditSummaryViewModel(degraded);
        Assert.True(degradedSummary.ShowStateCard);
        Assert.True(degradedSummary.IsWarning);
        Assert.Equal("Privacy-журнал показан частично", degradedSummary.StateTitle);
        Assert.Contains("retention-политикой", degradedSummary.StateDetail);
        Assert.Contains("повреждённых строк пропущено: 1", degradedSummary.StateDetail);

        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        var hostile = legacy with
        {
            Provider = "deepseek\u0007",
            Reason = "prefix " + secret,
            CorrelationId = "run\u0007" + secret,
            Findings = [new SecretFinding("custom\u0007kind", 1)],
        };
        var hostileEvent = Assert.Single(OperatorPrivacyAuditProjector.Project(new PrivacyAuditSnapshot([hostile], 0, false), 10).Events);
        Assert.DoesNotContain(secret, hostileEvent.ReasonSummary + hostileEvent.TextFallback + hostileEvent.Provider + string.Join(',', hostileEvent.FindingKinds));
        Assert.Contains("[REDACTED_SECRET]", hostileEvent.ReasonSummary);
        Assert.False(hostileEvent.Provider.Any(char.IsControl));
        Assert.False(hostileEvent.FindingKinds[0].Any(char.IsControl));
        Assert.False(hostileEvent.TextFallback.Where(character => character != '\n').Any(char.IsControl));
        Assert.False(hostileEvent.RunId!.Any(char.IsControl));
        Assert.DoesNotContain(secret, hostileEvent.RunId);

        var empty = OperatorPrivacyAuditProjector.Project(new PrivacyAuditSnapshot([], 0, false), 10);
        Assert.Equal(OperatorPrivacyAuditState.Empty, empty.State);
        var emptySummary = new OperatorPrivacyAuditSummaryViewModel(empty);
        Assert.True(emptySummary.ShowStateCard);
        Assert.True(emptySummary.IsInfo);
        Assert.Equal("Внешних запросов ещё не было", emptySummary.StateTitle);
        var unavailable = OperatorPrivacyAuditProjector.Project(new PrivacyAuditSnapshot([], 0, true), 10);
        Assert.Equal(OperatorPrivacyAuditState.Unavailable, unavailable.State);
        Assert.NotNull(unavailable.UnavailableReason);
        var unavailableSummary = new OperatorPrivacyAuditSummaryViewModel(unavailable);
        Assert.True(unavailableSummary.IsError);
        Assert.Equal("Privacy-журнал недоступен", unavailableSummary.StateTitle);
    }

    [Fact]
    public async Task ViewModel_ShowsAutonomousPlanAndExecutesBoundedPlannerSteps()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var provider = new FakeReasoningProvider("[{\"instruction\":\"создай папку alpha2\",\"tool\":\"create_folder\",\"args\":{\"path\":\"alpha2\"},\"verify\":{\"type\":\"dir_exists\",\"path\":\"alpha2\"}}]");
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру проекта alpha2";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.False(Directory.Exists(Path.Combine(rootPath, "alpha2")));
            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Contains("ни один шаг ещё не выполнялся", viewModel.StatusText);
            Assert.Contains("path=\"alpha2\"", viewModel.ConfirmationText);
            Assert.Contains("verify: dir_exists", viewModel.ConfirmationText);
            Assert.Contains("зависимости: нет", viewModel.ConfirmationText);
            Assert.Contains("Автономный план", viewModel.Transcript);
            Assert.Contains("create_folder", viewModel.Transcript);
            var pendingPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.ApprovalRequired, pendingPlan.Status);
            Assert.Equal(OperatorPlanPurpose.Initial, pendingPlan.Purpose);
            Assert.False(string.IsNullOrWhiteSpace(pendingPlan.PlanId));
            Assert.Null(pendingPlan.RunId);
            Assert.Equal(1, pendingPlan.TotalStepCount);
            Assert.Equal(0, pendingPlan.CompletedStepCount);
            Assert.False(pendingPlan.PartialMutationPossible);
            Assert.Contains("Автономный план", pendingPlan.ExactTextFallback);
            Assert.Contains("\n   tool: create_folder", pendingPlan.ExactTextFallback);
            var pendingStep = Assert.Single(pendingPlan.Steps);
            Assert.Equal(OperatorPlanStepStatus.Queued, pendingStep.Status);
            Assert.Equal("create_folder", pendingStep.Tool);
            Assert.Equal(ToolRiskLevel.LocalMutation, pendingStep.RiskLevel);
            Assert.True(pendingStep.TouchesFiles);
            Assert.False(pendingStep.UsesNetwork);
            Assert.Contains("path=", pendingStep.ArgumentSummary);
            Assert.Contains("dir_exists", pendingStep.VerificationSummary);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(Directory.Exists(Path.Combine(rootPath, "alpha2")));
            Assert.Contains("Автономный маршрут: выполнено 1/1", viewModel.StatusText);
            var completedPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Completed, completedPlan.Status);
            Assert.Equal(1, completedPlan.CompletedStepCount);
            Assert.Null(completedPlan.CurrentStepIndex);
            Assert.False(string.IsNullOrWhiteSpace(completedPlan.RunId));
            Assert.NotNull(completedPlan.StartedAtUtc);
            Assert.NotNull(completedPlan.FinishedAtUtc);
            Assert.True(completedPlan.PartialMutationPossible);
            var completedStep = Assert.Single(completedPlan.Steps);
            Assert.Equal(OperatorPlanStepStatus.Completed, completedStep.Status);
            Assert.NotNull(completedStep.DurationMs);
            Assert.False(completedStep.IsUncertain);
            Assert.Contains("dir_exists", completedStep.VerificationSummary);
            Assert.Equal(1, provider.RequestCount);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }


    [Fact]
    public async Task SimpleActionablePlannerFallbackExecutesCreateFolderInsteadOfManualInstructions()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-action-fallback-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var provider = new FakeReasoningProvider("""{"steps":[{"instruction":"создай папку fallback-alpha","tool":"create_folder","args":{"path":"fallback-alpha"}}]}""");
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создаю папку fallback-alpha";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(Directory.Exists(Path.Combine(rootPath, "fallback-alpha")));
            Assert.Contains("[Success] create_folder", viewModel.Transcript, StringComparison.Ordinal);
            Assert.DoesNotContain("mkdir", viewModel.Transcript, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, provider.RequestCount);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SimpleActionablePlannerFallbackStillRequiresApprovalWhenTargetDisagreesWithObjective()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-action-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var provider = new FakeReasoningProvider("""{"steps":[{"instruction":"создай папку unexpected-system","tool":"create_folder","args":{"path":"unexpected-system"}}]}""");
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создаю папку fallback-alpha";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "unexpected-system")));
            Assert.Contains("Автономный план", viewModel.Transcript, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_AutonomousPlanApprovalDisclosesSemanticScreenContext()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-screen-context-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var provider = new FakeReasoningProvider("[{\"instruction\":\"inspect save button\",\"tool\":\"list_window_elements\",\"args\":{\"window_title\":\"Editor\"}}]");
            var screen = new FakeSemanticScreenContextProvider(new ScreenSemanticSnapshot(true, "Editor", null, [new ScreenSemanticElement("Сохранить", "push-button", true)], 1, false, true));
            var viewModel = CreateViewModel(provider, autonomous: true, semanticScreenContextProvider: screen);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь нажатие кнопки сохранить в активном окне";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Equal(1, screen.CaptureCount);
            Assert.Contains("semantic screen context used", viewModel.ConfirmationText);
            Assert.Contains("<untrusted_screen_context>", provider.LastPrompt);
            Assert.Contains("Сохранить", provider.LastPrompt);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_OperatorPlanRedactsSecretShapedObjectiveAndArguments()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-plan-redaction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var secret = "sk-test-" + new string('a', 24);
            var plan = "[{\"instruction\":\"создай файл secret.txt\",\"tool\":\"create_file\",\"args\":{\"path\":\"secret.txt\",\"content\":\"" + secret + "\"}}]";
            var provider = new FakeReasoningProvider(plan);
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь файл и не показывай ключ " + secret;

            await viewModel.SubmitCommand.ExecuteAsync(null);

            var snapshot = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            var step = Assert.Single(snapshot.Steps);
            Assert.True(snapshot.IsRedacted);
            Assert.DoesNotContain(secret, snapshot.Objective);
            Assert.DoesNotContain(secret, snapshot.ExactTextFallback);
            Assert.DoesNotContain(secret, step.ArgumentSummary);
            Assert.False(step.Instruction.Any(char.IsControl));
            Assert.False(step.ArgumentSummary.Any(char.IsControl));
            Assert.False(snapshot.ExactTextFallback.Any(character => char.IsControl(character) && character is not '\n' and not '\r' and not '\t'));
            Assert.Contains("[REDACTED_SECRET]", step.ArgumentSummary);
            Assert.True(step.IsRedacted);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_CancelledAutonomousPlanApprovalDoesNotExecuteAnyStep()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var provider = new FakeReasoningProvider("[{\"instruction\":\"создай папку cancelled-plan\",\"tool\":\"create_folder\",\"args\":{\"path\":\"cancelled-plan\"}}]");
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру cancelled-plan";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.True(viewModel.SubmitCommand.CanExecute(null));
            viewModel.StopCommand.Execute(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "cancelled-plan")));
            Assert.Contains("действие не выполнялось", viewModel.StatusText);
            var cancelledPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Cancelled, cancelledPlan.Status);
            Assert.Null(cancelledPlan.CurrentStepIndex);
            Assert.Equal(0, cancelledPlan.CompletedStepCount);
            Assert.Equal(OperatorPlanStepStatus.Cancelled, Assert.Single(cancelledPlan.Steps).Status);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_FailedPostconditionRequiresSeparateExactRecoveryApproval()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var initialPlan = "[{\"instruction\":\"создай папку wrong-folder\",\"tool\":\"create_folder\",\"args\":{\"path\":\"wrong-folder\"},\"verify\":{\"type\":\"dir_exists\",\"path\":\"target-folder\"}}]";
            var recoveryPlan = "[{\"instruction\":\"создай папку target-folder\",\"tool\":\"create_folder\",\"args\":{\"path\":\"target-folder\"},\"verify\":{\"type\":\"dir_exists\",\"path\":\"target-folder\"}}]";
            var provider = new FakeReasoningProvider(initialPlan, recoveryPlan);
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру проекта target-folder";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.True(Directory.Exists(Path.Combine(rootPath, "wrong-folder")));
            Assert.False(Directory.Exists(Path.Combine(rootPath, "target-folder")));
            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Equal(2, provider.RequestCount);
            Assert.Contains("план восстановления", viewModel.ConfirmationText);
            Assert.Contains("не подтверждено реальным состоянием", viewModel.ConfirmationText);
            Assert.Contains("dir_exists", viewModel.ConfirmationText);
            Assert.Contains("target-folder", viewModel.ConfirmationText);
            Assert.Contains("ни один шаг восстановления ещё не выполнялся", viewModel.StatusText);
            var structuredRecovery = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanPurpose.Recovery, structuredRecovery.Purpose);
            Assert.Equal(OperatorPlanStatus.ApprovalRequired, structuredRecovery.Status);
            Assert.True(structuredRecovery.PartialMutationPossible);
            Assert.Contains("восстановление после шага 1", structuredRecovery.RecoverySummary);
            Assert.Contains("dir_exists", structuredRecovery.RecoverySummary);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(Directory.Exists(Path.Combine(rootPath, "target-folder")));
            Assert.Equal(2, provider.RequestCount);
            Assert.Contains("Автономный маршрут: выполнено 1/1", viewModel.StatusText);
            var completedRecovery = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Completed, completedRecovery.Status);
            Assert.Equal(OperatorPlanPurpose.Recovery, completedRecovery.Purpose);
            Assert.Contains("восстановление после шага 1", completedRecovery.RecoverySummary);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_BlockedToolFailureRequiresSeparateExactRecoveryApproval()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-blocked-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "existing.txt"), "already here");
            var initialPlan = "[{\"instruction\":\"создай файл existing.txt\",\"tool\":\"create_file\",\"args\":{\"path\":\"existing.txt\",\"content\":\"new\"}}]";
            var recoveryPlan = "[{\"instruction\":\"создай файл repaired.txt\",\"tool\":\"create_file\",\"args\":{\"path\":\"repaired.txt\",\"content\":\"new\"},\"verify\":{\"type\":\"file_exists\",\"path\":\"repaired.txt\"}}]";
            var provider = new FakeReasoningProvider(initialPlan, recoveryPlan);
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру проекта repaired-file";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.Equal(2, provider.RequestCount);
            Assert.False(File.Exists(Path.Combine(rootPath, "repaired.txt")));
            Assert.Contains("план восстановления", viewModel.ConfirmationText);
            Assert.Contains("остановлен до выполнения проверкой безопасности", viewModel.ConfirmationText);
            Assert.Contains("Детали:", viewModel.ConfirmationText);
            Assert.Contains("Цель уже существует", viewModel.ConfirmationText);
            Assert.DoesNotContain("Ожидалось:", viewModel.ConfirmationText);
            Assert.Contains("repaired.txt", viewModel.ConfirmationText);
            Assert.Contains("ни один шаг восстановления ещё не выполнялся", viewModel.StatusText);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(rootPath, "repaired.txt")));
            Assert.Equal(2, provider.RequestCount);
            Assert.Contains("Автономный маршрут: выполнено 1/1", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }


    [Fact]
    public async Task ViewModel_AutonomousConfirmationResumeDoesNotDuplicatePriorFailureAndKeepsRootFailure()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var initialPlan = """
                [{"instruction":"создай legacy doc","tool":"create_file","args":{"path":"bad.doc","content":"x"}},
                {"instruction":"создай script","tool":"create_file","args":{"path":"script.js","content":"console.log(1)"},"depends_on":[]},
                {"instruction":"создай dependent","tool":"create_folder","args":{"path":"after-script"},"depends_on":[2]}]
                """;
            var provider = new FakeReasoningProvider(initialPlan);
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру autonomous-resume-test";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsConfirmationRequired);
            Assert.False(File.Exists(Path.Combine(rootPath, "script.js")));
            Assert.Equal(1, viewModel.Transcript.Split("[Blocked] create_file").Length - 1);
            var waitingPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.ConfirmationRequired, waitingPlan.Status);
            Assert.Equal(1, waitingPlan.CurrentStepIndex);
            Assert.Equal(OperatorPlanStepStatus.Blocked, waitingPlan.Steps[0].Status);
            Assert.Equal(OperatorPlanStepStatus.ConfirmationRequired, waitingPlan.Steps[1].Status);
            Assert.Equal(OperatorPlanStepStatus.Queued, waitingPlan.Steps[2].Status);
            Assert.Equal(0, waitingPlan.CompletedStepCount);
            Assert.False(waitingPlan.RiskAssessmentUncertain);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(File.Exists(Path.Combine(rootPath, "script.js")));
            Assert.True(Directory.Exists(Path.Combine(rootPath, "after-script")));
            Assert.Equal(1, viewModel.Transcript.Split("[Blocked] create_file").Length - 1);
            var failedPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Blocked, failedPlan.Status);
            Assert.Equal(2, failedPlan.CompletedStepCount);
            Assert.Equal(OperatorPlanStepStatus.Blocked, failedPlan.Steps[0].Status);
            Assert.Equal(OperatorPlanStepStatus.Completed, failedPlan.Steps[1].Status);
            Assert.Equal(OperatorPlanStepStatus.Completed, failedPlan.Steps[2].Status);
            Assert.False(string.IsNullOrWhiteSpace(failedPlan.ErrorSummary));
            Assert.True(failedPlan.PartialMutationPossible);
            Assert.Contains("Автономный маршрут: выполнено 2/3", viewModel.StatusText);
            Assert.Contains("binary/document encoder", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }


    [Fact]
    public async Task ViewModel_AutonomousPauseResumeUsesStepBoundaryAndDoesNotRerunCompletedSteps()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-pause-" + Guid.NewGuid().ToString("N"));
        var changedRootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-changed-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        File.WriteAllText(Path.Combine(rootPath, "left.txt"), "left");
        File.WriteAllText(Path.Combine(rootPath, "right.txt"), "right");
        Directory.CreateDirectory(changedRootPath);
        try
        {
            var plan = """
                [{"instruction":"first scan","tool":"compare_files","args":{"left":"left.txt","right":"right.txt"},"depends_on":[]},
                {"instruction":"second scan","tool":"compare_files","args":{"left":"right.txt","right":"left.txt"},"depends_on":[1]}]
                """;
            var provider = new FakeReasoningProvider(plan);
            MainWindowViewModel? viewModel = null;
            var calls = 0;
            var action = new CallbackToolAction("compare_files", () =>
            {
                calls++;
                if (calls == 1)
                {
                    viewModel!.PauseAutonomousCommand.Execute(null);
                }
            });
            viewModel = CreateViewModel(provider, autonomous: true, additionalActions: [action]);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру autonomous-pause-test";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.Contains(rootPath, viewModel.ConfirmationText);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsAutonomousPaused);
            Assert.False(viewModel.IsBusy);
            Assert.True(viewModel.IsCompanionActivityStopVisible);
            Assert.Contains(rootPath, viewModel.CompanionActivityDetail);
            Assert.Equal(1, calls);
            Assert.True(viewModel.ResumeAutonomousCommand.CanExecute(null));
            Assert.True(viewModel.SubmitCommand.CanExecute(null));
            Assert.True(viewModel.StopCommand.CanExecute(null));
            Assert.Contains("безопасной границе перед шагом 2", viewModel.StatusText);
            Assert.Contains("Продолжить", viewModel.StatusText);
            var pausedPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Paused, pausedPlan.Status);
            Assert.Equal(1, pausedPlan.CurrentStepIndex);
            Assert.Equal(1, pausedPlan.CompletedStepCount);
            Assert.NotNull(pausedPlan.PausedAtUtc);
            Assert.False(string.IsNullOrWhiteSpace(pausedPlan.RunId));
            Assert.Equal(OperatorPlanStepStatus.Completed, pausedPlan.Steps[0].Status);
            Assert.Equal(OperatorPlanStepStatus.Paused, pausedPlan.Steps[1].Status);

            viewModel.DraftCommand = "который час";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsAutonomousPaused);
            Assert.True(viewModel.HasQueuedCommands);
            Assert.Single(viewModel.QueuedCommands);
            Assert.Equal(1, calls);

            viewModel.QueuedCommands[0].CancelCommand.Execute(null);
            Assert.False(viewModel.HasQueuedCommands);

            viewModel.TrustedRootPath = changedRootPath;
            await viewModel.ResumeAutonomousCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsAutonomousPaused);
            Assert.Equal(2, calls);
            Assert.Equal([rootPath, rootPath], action.TrustedRoots);
            Assert.Contains("Автономный маршрут: выполнено 2/2", viewModel.StatusText);
            Assert.Contains("продолжение после паузы", viewModel.Transcript);
            var resumedPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Completed, resumedPlan.Status);
            Assert.Equal(2, resumedPlan.CompletedStepCount);
            Assert.All(resumedPlan.Steps, step => Assert.Equal(OperatorPlanStepStatus.Completed, step.Status));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(changedRootPath, recursive: true);
        }
    }




    [Fact]
    public async Task ViewModel_QueuedCommandsRunSeriallyInFifoOrderWithCapturedRootAndIndividualCancel()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-root-" + Guid.NewGuid().ToString("N"));
        var changedRootPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-changed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        File.WriteAllText(Path.Combine(rootPath, "left.txt"), "left");
        File.WriteAllText(Path.Combine(rootPath, "right.txt"), "right");
        Directory.CreateDirectory(changedRootPath);
        var action = new BlockingToolAction("compare_files");
        try
        {
            var plan = "[{\"instruction\":\"ожидающий scan\",\"tool\":\"compare_files\",\"args\":{\"left\":\"left.txt\",\"right\":\"right.txt\"}}]";
            var viewModel = CreateViewModel(new FakeReasoningProvider(plan), autonomous: true, additionalActions: [action]);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру queue-fifo-test";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            var executionTask = viewModel.ConfirmCommand.ExecuteAsync(null);
            await action.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(viewModel.IsBusy);
            Assert.Equal("В очередь", viewModel.SubmitButtonText);
            await WaitUntilAsync(() => viewModel.OperatorPlan is { } operatorPlan && operatorPlan.Steps.Count != 0 && operatorPlan.Steps[0].Status == OperatorPlanStepStatus.Running, "operator plan step did not reach running state");
            var runningPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Running, runningPlan.Status);
            Assert.Equal(0, runningPlan.CurrentStepIndex);
            Assert.False(string.IsNullOrWhiteSpace(runningPlan.RunId));
            Assert.NotNull(runningPlan.StartedAtUtc);
            Assert.Equal(OperatorPlanStepStatus.Running, Assert.Single(runningPlan.Steps).Status);

            viewModel.DraftCommand = "создай папку queue-one";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            viewModel.DraftCommand = "создай папку queue-two";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            viewModel.DraftCommand = "создай папку queue-three";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(viewModel.HasQueuedCommands);
            Assert.Equal(3, viewModel.QueuedCommands.Count);
            Assert.Equal("3 команды ожидают · строго в порядке постановки · максимум 10 · только этот запуск", viewModel.QueuedCommandsSummary);
            Assert.Equal(string.Empty, viewModel.DraftCommand);
            Assert.Contains(rootPath, viewModel.QueuedCommands[0].TrustedRootPreview);

            viewModel.QueuedCommands[1].CancelCommand.Execute(null);

            Assert.Equal(2, viewModel.QueuedCommands.Count);
            Assert.Equal("1.", viewModel.QueuedCommands[0].PositionText);
            Assert.Equal("2.", viewModel.QueuedCommands[1].PositionText);
            Assert.Contains("queue-three", viewModel.QueuedCommands[1].CommandPreview);
            Assert.Contains("отменена до начала выполнения", viewModel.Transcript);

            viewModel.TrustedRootPath = changedRootPath;
            viewModel.DraftCommand = "черновик пользователя";
            action.Release.SetResult();
            await executionTask;
            await WaitUntilAsync(() => !viewModel.IsBusy && !viewModel.HasQueuedCommands, "queued commands did not finish");

            Assert.True(Directory.Exists(Path.Combine(rootPath, "queue-one")));
            Assert.False(Directory.Exists(Path.Combine(rootPath, "queue-two")));
            Assert.True(Directory.Exists(Path.Combine(rootPath, "queue-three")));
            Assert.False(Directory.Exists(Path.Combine(changedRootPath, "queue-one")));
            Assert.False(Directory.Exists(Path.Combine(changedRootPath, "queue-three")));
            var firstIndex = viewModel.Transcript.IndexOf("> очередь: создай папку queue-one", StringComparison.Ordinal);
            var thirdIndex = viewModel.Transcript.IndexOf("> очередь: создай папку queue-three", StringComparison.Ordinal);
            Assert.True(firstIndex >= 0 && thirdIndex > firstIndex);
            Assert.DoesNotContain("> очередь: создай папку queue-two", viewModel.Transcript);
            Assert.Equal("черновик пользователя", viewModel.DraftCommand);
            Assert.Equal("Выполнить", viewModel.SubmitButtonText);
        }
        finally
        {
            action.Release.TrySetResult();
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }

            if (Directory.Exists(changedRootPath))
            {
                Directory.Delete(changedRootPath, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ViewModel_QueuedCommandsDoNotBypassPendingPlanApproval()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-approval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "blocker.txt"), "delete me");
            var plan = "[{\"instruction\":\"создай папку queued-plan\",\"tool\":\"create_folder\",\"args\":{\"path\":\"queued-plan\"}}]";
            var provider = new FakeReasoningProvider(plan);
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "удали файл blocker.txt";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsConfirmationRequired);
            Assert.NotNull(viewModel.OperatorConfirmation);
            Assert.Equal(OperatorConfirmationActionKind.FileDelete, viewModel.OperatorConfirmation!.ActionKind);
            Assert.Equal(OperatorConfirmationRisk.Destructive, viewModel.OperatorConfirmation.Risk);
            Assert.True(viewModel.OperatorConfirmation.Irreversible);
            Assert.Equal(1, viewModel.OperatorConfirmation.AffectedItemCount);
            Assert.True(viewModel.OperatorConfirmation.AffectedByteCount >= 0);

            viewModel.DraftCommand = "подготовь структуру queue-approval-test";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            viewModel.DraftCommand = "создай папку queued-after";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.Equal(2, viewModel.QueuedCommands.Count);

            viewModel.CancelConfirmationCommand.Execute(null);
            await WaitUntilAsync(() => viewModel.IsConfirmationRequired, "queued autonomous plan approval did not appear");

            Assert.Single(viewModel.QueuedCommands);
            Assert.Contains("queued-plan", viewModel.ConfirmationText);
            Assert.NotNull(viewModel.OperatorConfirmation);
            Assert.Equal(OperatorConfirmationKind.AutonomousPlan, viewModel.OperatorConfirmation!.Kind);
            Assert.Equal(OperatorConfirmationActionKind.AutonomousPlanExecution, viewModel.OperatorConfirmation.ActionKind);
            Assert.Equal(1, viewModel.OperatorConfirmation.PlanStepCount);
            Assert.False(viewModel.OperatorConfirmation.AdditionalExactConfirmationsPossible);
            Assert.Equal(viewModel.ConfirmationText, viewModel.OperatorConfirmation.ExactTextFallback);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "queued-after")));

            viewModel.CancelConfirmationCommand.Execute(null);
            await WaitUntilAsync(() => !viewModel.IsBusy && !viewModel.HasQueuedCommands && !viewModel.IsConfirmationRequired, "queued deterministic command did not finish");

            Assert.False(Directory.Exists(Path.Combine(rootPath, "queued-plan")));
            Assert.True(Directory.Exists(Path.Combine(rootPath, "queued-after")));
            Assert.True(File.Exists(Path.Combine(rootPath, "blocker.txt")));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }
        }
    }


    [Fact]
    public async Task ViewModel_CommandQueueIsBoundedAndOverflowKeepsDraft()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "blocker.txt"), "delete me");
            var viewModel = CreateViewModel();
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "удали файл blocker.txt";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsConfirmationRequired);

            for (var index = 0; index < 10; index++)
            {
                viewModel.DraftCommand = "который час";
                await viewModel.SubmitCommand.ExecuteAsync(null);
            }

            Assert.Equal(10, viewModel.QueuedCommands.Count);
            viewModel.DraftCommand = "информация о системе";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Equal(10, viewModel.QueuedCommands.Count);
            Assert.Equal("информация о системе", viewModel.DraftCommand);
            Assert.Contains("Очередь команд заполнена", viewModel.StatusText);

            while (viewModel.QueuedCommands.Count > 0)
            {
                viewModel.QueuedCommands[0].CancelCommand.Execute(null);
            }

            viewModel.CancelConfirmationCommand.Execute(null);
            Assert.False(viewModel.HasQueuedCommands);
            Assert.True(File.Exists(Path.Combine(rootPath, "blocker.txt")));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }
        }
    }


    [Fact]
    public async Task ViewModel_PersistedQueueRestoresWithoutAutoExecutionAndResumesFifoAfterExplicitContinue()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-restore-root-" + Guid.NewGuid().ToString("N"));
        var dataPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-restore-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        Directory.CreateDirectory(dataPath);
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "blocker.txt"), "delete me");
            var queuePath = Path.Combine(dataPath, "command_queue.json");
            var store = new JsonCommandQueueStore(queuePath);
            var firstViewModel = CreateViewModel(commandQueueStore: store);
            firstViewModel.TrustedRootPath = rootPath;
            firstViewModel.DraftCommand = "удали файл blocker.txt";
            await firstViewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(firstViewModel.IsConfirmationRequired);

            firstViewModel.DraftCommand = "создай папку restored-one";
            await firstViewModel.SubmitCommand.ExecuteAsync(null);
            firstViewModel.DraftCommand = "создай папку restored-two";
            await firstViewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(File.Exists(queuePath));
            Assert.Equal(2, store.Load(out _).Count);

            var restoredViewModel = CreateViewModel(commandQueueStore: store);

            Assert.True(restoredViewModel.HasQueuedCommands);
            Assert.True(restoredViewModel.IsRestoredQueueAwaitingResume);
            Assert.Equal(2, restoredViewModel.QueuedCommands.Count);
            Assert.Contains("не выполнено автоматически", restoredViewModel.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("восстановлена", restoredViewModel.QueuedCommandsSummary, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "restored-one")));
            Assert.False(Directory.Exists(Path.Combine(rootPath, "restored-two")));

            restoredViewModel.ResumeRestoredQueueCommand.Execute(null);
            await WaitUntilAsync(() => !restoredViewModel.IsBusy && !restoredViewModel.HasQueuedCommands, "restored queue did not finish");

            Assert.True(Directory.Exists(Path.Combine(rootPath, "restored-one")));
            Assert.True(Directory.Exists(Path.Combine(rootPath, "restored-two")));
            Assert.False(File.Exists(queuePath));
            var firstIndex = restoredViewModel.Transcript.IndexOf("> очередь: создай папку restored-one", StringComparison.Ordinal);
            var secondIndex = restoredViewModel.Transcript.IndexOf("> очередь: создай папку restored-two", StringComparison.Ordinal);
            Assert.True(firstIndex >= 0 && secondIndex > firstIndex);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }

            if (Directory.Exists(dataPath))
            {
                Directory.Delete(dataPath, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ViewModel_QueuePersistenceFailureDoesNotEnqueueOrStartCommand()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-fail-root-" + Guid.NewGuid().ToString("N"));
        var blockerPath = Path.Combine(Path.GetTempPath(), "artas-ui-queue-blocker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        File.WriteAllText(blockerPath, "not a directory");
        try
        {
            File.WriteAllText(Path.Combine(rootPath, "blocker.txt"), "delete me");
            var store = new JsonCommandQueueStore(Path.Combine(blockerPath, "command_queue.json"));
            var viewModel = CreateViewModel(commandQueueStore: store);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "удали файл blocker.txt";
            await viewModel.SubmitCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsConfirmationRequired);

            viewModel.DraftCommand = "создай папку not-persisted";
            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.False(viewModel.HasQueuedCommands);
            Assert.Equal("создай папку not-persisted", viewModel.DraftCommand);
            Assert.Contains("не добавлена", viewModel.StatusText, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "not-persisted")));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }

            if (File.Exists(blockerPath))
            {
                File.Delete(blockerPath);
            }
        }
    }

    [Fact]
    public async Task ViewModel_PausedAutonomousResumeKeepsStateWhenTrustedRootIsUnavailable()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-pause-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        File.WriteAllText(Path.Combine(rootPath, "left.txt"), "left");
        File.WriteAllText(Path.Combine(rootPath, "right.txt"), "right");
        try
        {
            var plan = """
                [{"instruction":"first scan","tool":"compare_files","args":{"left":"left.txt","right":"right.txt"},"depends_on":[]},
                {"instruction":"second scan","tool":"compare_files","args":{"left":"right.txt","right":"left.txt"},"depends_on":[1]}]
                """;
            var provider = new FakeReasoningProvider(plan);
            MainWindowViewModel? viewModel = null;
            var calls = 0;
            var action = new CallbackToolAction("compare_files", () =>
            {
                calls++;
                if (calls == 1)
                {
                    viewModel!.PauseAutonomousCommand.Execute(null);
                }
            });
            viewModel = CreateViewModel(provider, autonomous: true, additionalActions: [action]);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру autonomous-pause-test";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);
            Directory.Delete(rootPath, recursive: true);

            await viewModel.ResumeAutonomousCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsAutonomousPaused);
            Assert.Equal(1, calls);
            Assert.Contains("маршрут сохранён", viewModel.StatusText);

            Directory.CreateDirectory(rootPath);
            await viewModel.ResumeAutonomousCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsAutonomousPaused);
            Assert.Equal(2, calls);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ViewModel_PausedAutonomousRunCanBeCancelledWithoutExecutingRemainingSteps()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-pause-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        File.WriteAllText(Path.Combine(rootPath, "left.txt"), "left");
        File.WriteAllText(Path.Combine(rootPath, "right.txt"), "right");
        try
        {
            var plan = """
                [{"instruction":"first scan","tool":"compare_files","args":{"left":"left.txt","right":"right.txt"},"depends_on":[]},
                {"instruction":"second scan","tool":"compare_files","args":{"left":"right.txt","right":"left.txt"},"depends_on":[1]}]
                """;
            var provider = new FakeReasoningProvider(plan);
            MainWindowViewModel? viewModel = null;
            var calls = 0;
            var action = new CallbackToolAction("compare_files", () =>
            {
                calls++;
                if (calls == 1)
                {
                    viewModel!.PauseAutonomousCommand.Execute(null);
                }
            });
            viewModel = CreateViewModel(provider, autonomous: true, additionalActions: [action]);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру autonomous-pause-test";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);
            viewModel.StopCommand.Execute(null);

            Assert.False(viewModel.IsAutonomousPaused);
            Assert.False(viewModel.IsCompanionActivityStopVisible);
            Assert.Equal(1, calls);
            Assert.False(viewModel.ResumeAutonomousCommand.CanExecute(null));
            Assert.True(viewModel.SubmitCommand.CanExecute(null));
            Assert.Contains("отменён после паузы", viewModel.StatusText);
            Assert.Contains("не откатываются автоматически", viewModel.StatusText);
            var cancelledPlan = viewModel.OperatorPlan ?? throw new InvalidOperationException("Operator plan state is missing.");
            Assert.Equal(OperatorPlanStatus.Cancelled, cancelledPlan.Status);
            Assert.Null(cancelledPlan.CurrentStepIndex);
            Assert.Equal(OperatorPlanStepStatus.Completed, cancelledPlan.Steps[0].Status);
            Assert.Equal(OperatorPlanStepStatus.Cancelled, cancelledPlan.Steps[1].Status);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_CancelledRecoveryDoesNotExecuteAndDisclosesPriorMutation()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var initialPlan = "[{\"instruction\":\"создай папку wrong-cancel\",\"tool\":\"create_folder\",\"args\":{\"path\":\"wrong-cancel\"},\"verify\":{\"type\":\"dir_exists\",\"path\":\"target-folder\"}}]";
            var recoveryPlan = "[{\"instruction\":\"создай папку target-folder\",\"tool\":\"create_folder\",\"args\":{\"path\":\"target-folder\"}}]";
            var provider = new FakeReasoningProvider(initialPlan, recoveryPlan);
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру проекта target-folder";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);
            viewModel.StopCommand.Execute(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(Directory.Exists(Path.Combine(rootPath, "wrong-cancel")));
            Assert.False(Directory.Exists(Path.Combine(rootPath, "target-folder")));
            Assert.Contains("шаги восстановления не выполнялись", viewModel.StatusText);
            Assert.Contains("могло уже изменить систему", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_RecoveryDepthIsBoundedAndDoesNotReplanSilently()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var initialPlan = "[{\"instruction\":\"создай папку wrong-one\",\"tool\":\"create_folder\",\"args\":{\"path\":\"wrong-one\"},\"verify\":{\"type\":\"dir_exists\",\"path\":\"target-folder\"}}]";
            var failingRecoveryPlan = "[{\"instruction\":\"создай папку wrong-two\",\"tool\":\"create_folder\",\"args\":{\"path\":\"wrong-two\"},\"verify\":{\"type\":\"dir_exists\",\"path\":\"target-folder\"}}]";
            var provider = new FakeReasoningProvider(initialPlan, failingRecoveryPlan, "SHOULD-NOT-BE-CALLED");
            var viewModel = CreateViewModel(provider, autonomous: true);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру проекта target-folder";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);
            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.False(viewModel.IsConfirmationRequired);
            Assert.True(Directory.Exists(Path.Combine(rootPath, "wrong-two")));
            Assert.False(Directory.Exists(Path.Combine(rootPath, "target-folder")));
            Assert.Equal(2, provider.RequestCount);
            Assert.Contains("Постусловие шага не подтверждено", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_AutonomousStepsPublishRealCompanionProgress()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-autonomous-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var provider = new FakeReasoningProvider("[{\"instruction\":\"создай папку alpha3\",\"tool\":\"create_folder\",\"args\":{\"path\":\"alpha3\"}},{\"instruction\":\"создай файл alpha3/notes.txt\",\"tool\":\"create_file\",\"args\":{\"path\":\"alpha3/notes.txt\",\"content\":\"hello\"}}]");
            var viewModel = CreateViewModel(provider, autonomous: true);
            var details = new List<string>();
            var progressValues = new List<string>();
            viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.CompanionActivityDetail))
                {
                    details.Add(viewModel.CompanionActivityDetail);
                }
                else if (args.PropertyName == nameof(MainWindowViewModel.CompanionActivityProgressText))
                {
                    progressValues.Add(viewModel.CompanionActivityProgressText);
                }
            };
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "подготовь структуру проекта alpha3";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.False(File.Exists(Path.Combine(rootPath, "alpha3/notes.txt")));
            Assert.True(viewModel.IsConfirmationRequired);

            await viewModel.ConfirmCommand.ExecuteAsync(null);

            Assert.True(File.Exists(Path.Combine(rootPath, "alpha3/notes.txt")));
            Assert.Contains(details, value => value.Contains("Шаг 1 из 2: создай папку alpha3", StringComparison.Ordinal));
            Assert.Contains(details, value => value.Contains("Шаг 2 из 2: создай файл alpha3/notes.txt", StringComparison.Ordinal));
            Assert.Contains("1/2", progressValues);
            Assert.Contains("2/2", progressValues);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void ViewModel_AcceptsSessionApiKeyWithoutEchoingIt()
    {
        var credentials = new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider();
        var viewModel = CreateViewModel(credentialProvider: credentials);
        var key = "sk-test-" + new string('a', 32);
        viewModel.ApiKeyDraft = key;

        viewModel.SaveApiKeyCommand.Execute(null);

        Assert.True(credentials.TryGetApiKey(out var resolved));
        Assert.Equal(key, resolved);
        Assert.Equal(string.Empty, viewModel.ApiKeyDraft);
        Assert.DoesNotContain(key, viewModel.StatusText);
        Assert.DoesNotContain(key, viewModel.CredentialStatus);
        Assert.DoesNotContain(key, viewModel.Transcript);
    }

    [Fact]
    public async Task ViewModel_PersistsApiKeyOnlyThroughSecureStoreWithoutEchoingIt()
    {
        var store = new MemorySecureCredentialStore();
        var credentials = new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider(store);
        var viewModel = CreateViewModel(credentialProvider: credentials);
        var key = "sk-test-" + new string('b', 32);
        viewModel.ApiKeyDraft = key;

        await viewModel.SavePersistentApiKeyCommand.ExecuteAsync(null);

        Assert.Equal(key, store.StoredValue);
        Assert.True(credentials.TryGetApiKey(out var resolved));
        Assert.Equal(key, resolved);
        Assert.Equal(string.Empty, viewModel.ApiKeyDraft);
        Assert.Contains("системном хранилище", viewModel.CredentialStatus, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(key, viewModel.StatusText);
        Assert.DoesNotContain(key, viewModel.CredentialStatus);
        Assert.DoesNotContain(key, viewModel.Transcript);
    }

    [Fact]
    public async Task ViewModel_ClearApiKeyRemovesInMemoryAndPersistentCopies()
    {
        var store = new MemorySecureCredentialStore();
        var credentials = new Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider(store);
        var viewModel = CreateViewModel(credentialProvider: credentials);
        var key = "sk-test-" + new string('c', 32);
        viewModel.ApiKeyDraft = key;
        await viewModel.SavePersistentApiKeyCommand.ExecuteAsync(null);

        await viewModel.ClearApiKeyCommand.ExecuteAsync(null);

        Assert.Null(store.StoredValue);
        Assert.False(credentials.TryGetApiKey(out _));
        Assert.DoesNotContain(key, viewModel.StatusText);
        Assert.DoesNotContain(key, viewModel.CredentialStatus);
    }





    [Fact]
    public void StopCommand_IsDisabledWhenNothingIsActive()
    {
        var viewModel = CreateViewModel();

        Assert.False(viewModel.StopCommand.CanExecute(null));
    }

    [Fact]
    public void SubmitCommand_IsDisabledWhileSuggestionPopupIsOpen()
    {
        var viewModel = CreateViewModel();

        viewModel.IsCommandSuggestionOpen = true;

        Assert.False(viewModel.SubmitCommand.CanExecute(null));
        viewModel.IsCommandSuggestionOpen = false;
        Assert.True(viewModel.SubmitCommand.CanExecute(null));
    }






    [Fact]
    public async Task ApplyPrivacyMode_PersistsAndUpdatesRuntimeGateway()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-privacy-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var store = new Artas.Infrastructure.Configuration.ArtasConfigStore(Path.Combine(directory, "artas_config.json"));
            var gateway = new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true));
            var viewModel = CreateViewModel(configStore: store, privacyGateway: gateway);
            viewModel.SelectedPrivacyMode = viewModel.PrivacyModeOptions.Single(option => option.Value == "local_only");

            await viewModel.ApplyPrivacyModeCommand.ExecuteAsync(null);

            Assert.Equal("local_only", gateway.Mode);
            Assert.Equal("Только локально", viewModel.AppliedPrivacyModeLabel);
            var persisted = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "artas_config.json")))!.AsObject();
            Assert.Equal("local_only", persisted["privacy_mode"]?.GetValue<string>());
            Assert.Equal("Режим приватности применён сразу и сохранён для следующих запусков.", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyPrivacyMode_ConfigFailureDoesNotChangeRuntimeGateway()
    {
        var gateway = new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true));
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), privacyGateway: gateway);
        viewModel.SelectedPrivacyMode = viewModel.PrivacyModeOptions.Single(option => option.Value == "local_only");

        await viewModel.ApplyPrivacyModeCommand.ExecuteAsync(null);

        Assert.Equal("hybrid", gateway.Mode);
        Assert.Contains("не удалось сохранить", viewModel.StatusText);
    }

    [Fact]
    public async Task ApplyPrivacyMode_CustomModeCanBeReappliedWithoutRewritingHiddenRules()
    {
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["privacy_mode"] = JsonValue.Create("custom");
        var configLoad = new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []);
        var store = new RecordingConfigStore();
        var gateway = new PrivacyGateway("custom", 12000, new PrivacyCustomRules(false, true, true, false, false));
        var viewModel = CreateViewModel(configStore: store, configLoad: configLoad, privacyGateway: gateway);

        Assert.Equal("custom", viewModel.SelectedPrivacyMode.Value);
        Assert.Equal(4, viewModel.PrivacyModeOptions.Count);

        viewModel.SelectedPrivacyMode = viewModel.PrivacyModeOptions.Single(option => option.Value == "hybrid");
        await viewModel.ApplyPrivacyModeCommand.ExecuteAsync(null);
        viewModel.SelectedPrivacyMode = viewModel.PrivacyModeOptions.Single(option => option.Value == "custom");
        await viewModel.ApplyPrivacyModeCommand.ExecuteAsync(null);

        Assert.Equal("custom", gateway.Mode);
        Assert.Equal("custom", store.LastPatch?["privacy_mode"]?.GetValue<string>());
        Assert.Equal("Режим приватности применён сразу и сохранён для следующих запусков.", viewModel.StatusText);
    }

    [Fact]
    public async Task SetAutoRules_PersistsRulesAndModeInOnePatchAndUpdatesRuntime()
    {
        var store = new RecordingConfigStore();
        var gateway = new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true));
        var viewModel = CreateViewModel(configStore: store, privacyGateway: gateway);
        var rules = new PrivacyCustomRules(false, false, false, false, false);

        await viewModel.SetAutoRulesAsync(rules);

        Assert.Equal(1, store.SaveCount);
        Assert.Equal("custom", store.LastPatch?["privacy_mode"]?.GetValue<string>());
        Assert.False(store.LastPatch?["privacy_custom_allow_cloud"]?.GetValue<bool>() ?? true);
        Assert.Equal("custom", gateway.Mode);
        Assert.False(gateway.CustomRules.AllowCloud);
        Assert.Equal("custom", viewModel.SelectedPrivacyMode.Value);
        Assert.Contains("автоматического режима выключен", viewModel.StatusText);
    }

    [Fact]
    public async Task SetAutoRules_ConfigFailureDoesNotPartiallyChangeRuntimeGateway()
    {
        var gateway = new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true));
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), privacyGateway: gateway);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            viewModel.SetAutoRulesAsync(new PrivacyCustomRules(false, false, false, false, false)));

        Assert.Equal("hybrid", gateway.Mode);
        Assert.True(gateway.CustomRules.AllowCloud);
        Assert.True(gateway.CustomRules.AllowFileContext);
        Assert.Contains("не удалось сохранить", viewModel.StatusText);
    }

    [Fact]
    public async Task SetAutoRules_EnableCloudUsesCustomRulesImmediately()
    {
        var store = new RecordingConfigStore();
        var gateway = new PrivacyGateway("local_only", 12000, new PrivacyCustomRules(false, true, true, false, false));
        var viewModel = CreateViewModel(configStore: store, privacyGateway: gateway);
        var rules = new PrivacyCustomRules(true, false, true, true, false);

        await viewModel.SetAutoRulesAsync(rules);

        Assert.Equal("custom", gateway.Mode);
        Assert.Equal("custom", store.LastPatch?["privacy_mode"]?.GetValue<string>());
        Assert.False(gateway.CustomRules.BlockOnSecrets);
        Assert.True(gateway.CustomRules.AllowFileContext);
        Assert.False(gateway.CustomRules.AllowMemoryContext);
        Assert.Contains("автоматического режима включён", viewModel.StatusText);
    }

    [Fact]
    public void PrivacyModeDescriptionChangesWithSelection()
    {
        var viewModel = CreateViewModel();
        var initial = viewModel.PrivacyModeDescription;

        viewModel.SelectedPrivacyMode = viewModel.PrivacyModeOptions.Single(option => option.Value == "privacy_first");

        Assert.NotEqual(initial, viewModel.PrivacyModeDescription);
        Assert.Contains("блокируются", viewModel.PrivacyModeDescription);
    }

    [Fact]
    public async Task ApplyModelRouting_PersistsValidatedManualSettingsAndUpdatesRuntime()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-model-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var mainPath = Path.Combine(directory, "main.gguf");
            var fastPath = Path.Combine(directory, "fast.gguf");
            await File.WriteAllBytesAsync(mainPath, CreateModelBytes(4096));
            await File.WriteAllBytesAsync(fastPath, CreateModelBytes(4096));
            using var store = new Artas.Infrastructure.Configuration.ArtasConfigStore(Path.Combine(directory, "artas_config.json"));
            var runtimeSettings = new RuntimeModelSettings(new JsonObject());
            var viewModel = CreateViewModel(configStore: store, runtimeModelSettings: runtimeSettings);
            viewModel.SelectedModelSelectionMode = viewModel.ModelSelectionModeOptions.Single(option => option.Value == "manual");
            viewModel.ModelPathDraft = mainPath;
            viewModel.FastModelPathDraft = fastPath;
            viewModel.FastModelEnabled = true;

            await viewModel.ApplyModelRoutingCommand.ExecuteAsync(null);

            Assert.Equal("manual", runtimeSettings.Snapshot.SelectionMode);
            Assert.Equal(mainPath, runtimeSettings.Snapshot.ModelPath);
            Assert.Equal(fastPath, runtimeSettings.Snapshot.FastModelPath);
            Assert.True(runtimeSettings.Snapshot.FastModelEnabled);
            var persisted = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "artas_config.json")))!.AsObject();
            Assert.Equal("manual", persisted["model_selection_mode"]?.GetValue<string>());
            Assert.Equal(mainPath, persisted["model_path"]?.GetValue<string>());
            Assert.Equal(fastPath, persisted["fast_model_path"]?.GetValue<string>());
            Assert.True(persisted["fast_model_enabled"]?.GetValue<bool>());
            Assert.Contains("применены сразу", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyModelRouting_AutoClearsManualPathWithoutValidatingStaleFile()
    {
        var store = new RecordingConfigStore();
        var stalePath = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".gguf");
        var runtimeSettings = new RuntimeModelSettings(new JsonObject
        {
            ["model_selection_mode"] = "manual",
            ["model_path"] = stalePath,
            ["fast_model_enabled"] = true,
            ["fast_model_path"] = string.Empty,
        });
        var viewModel = CreateViewModel(configStore: store, runtimeModelSettings: runtimeSettings);

        Assert.Equal("manual", viewModel.SelectedModelSelectionMode.Value);
        viewModel.SelectedModelSelectionMode = viewModel.ModelSelectionModeOptions.Single(option => option.Value == "auto");
        await viewModel.ApplyModelRoutingCommand.ExecuteAsync(null);

        Assert.Equal("auto", runtimeSettings.Snapshot.SelectionMode);
        Assert.Equal(string.Empty, runtimeSettings.Snapshot.ModelPath);
        Assert.Equal(string.Empty, viewModel.ModelPathDraft);
        Assert.Equal(string.Empty, store.LastPatch?["model_path"]?.GetValue<string>());
    }

    [Fact]
    public async Task ApplyModelRouting_InvalidManualModelDoesNotPersistOrMutateRuntime()
    {
        var store = new RecordingConfigStore();
        var runtimeSettings = new RuntimeModelSettings(new JsonObject());
        var viewModel = CreateViewModel(configStore: store, runtimeModelSettings: runtimeSettings);
        viewModel.SelectedModelSelectionMode = viewModel.ModelSelectionModeOptions.Single(option => option.Value == "manual");
        viewModel.ModelPathDraft = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".gguf");

        await viewModel.ApplyModelRoutingCommand.ExecuteAsync(null);

        Assert.Null(store.LastPatch);
        Assert.Equal("auto", runtimeSettings.Snapshot.SelectionMode);
        Assert.Contains("не существует", viewModel.StatusText);
    }

    [Fact]
    public async Task ApplyModelRouting_PinnedCatalogFileNameRequiresExactArtifactValidation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-model-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var catalogPath = Path.Combine(directory, PinnedModelCatalog.LightweightQwen.FileName);
            await File.WriteAllBytesAsync(catalogPath, CreateModelBytes(4096));
            using var httpClient = new HttpClient();
            using var downloadService = new PinnedModelDownloadService(httpClient, Path.Combine(directory, "data"), PinnedModelCatalog.LightweightQwen);
            var store = new RecordingConfigStore();
            var runtimeSettings = new RuntimeModelSettings(new JsonObject());
            var viewModel = CreateViewModel(configStore: store, runtimeModelSettings: runtimeSettings, modelDownloadService: downloadService);
            viewModel.SelectedModelSelectionMode = viewModel.ModelSelectionModeOptions.Single(option => option.Value == "manual");
            viewModel.ModelPathDraft = catalogPath;

            await viewModel.ApplyModelRoutingCommand.ExecuteAsync(null);

            Assert.Null(store.LastPatch);
            Assert.Equal("auto", runtimeSettings.Snapshot.SelectionMode);
            Assert.Contains("точную проверку размера и SHA-256", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyModelRouting_ConfigFailureDoesNotMutateRuntime()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-model-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var mainPath = Path.Combine(directory, "main.gguf");
            await File.WriteAllBytesAsync(mainPath, CreateModelBytes(4096));
            var runtimeSettings = new RuntimeModelSettings(new JsonObject());
            var viewModel = CreateViewModel(configStore: new FailingConfigStore(), runtimeModelSettings: runtimeSettings);
            viewModel.SelectedModelSelectionMode = viewModel.ModelSelectionModeOptions.Single(option => option.Value == "manual");
            viewModel.ModelPathDraft = mainPath;

            await viewModel.ApplyModelRoutingCommand.ExecuteAsync(null);

            Assert.Equal("auto", runtimeSettings.Snapshot.SelectionMode);
            Assert.Contains("не удалось сохранить", viewModel.StatusText);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ApplyReasoningSettings_PersistsAtomicallyAndUpdatesRuntime()
    {
        var store = new RecordingConfigStore();
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var viewModel = CreateViewModel(configStore: store, runtimeReasoningSettings: runtimeSettings);

        Assert.False(viewModel.LocalThinkingEnabledDraft);
        Assert.True(viewModel.DeepSeekEnabledDraft);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekChatModel, viewModel.SelectedDeepSeekModel.Value);

        viewModel.LocalThinkingEnabledDraft = true;
        viewModel.DeepSeekEnabledDraft = false;
        viewModel.SelectedDeepSeekModel = viewModel.DeepSeekModelOptions.Single(option => option.Value == RuntimeReasoningSettings.DeepSeekReasonerModel);
        await viewModel.ApplyReasoningSettingsCommand.ExecuteAsync(null);

        Assert.Equal(3, store.LastPatch?.Count);
        Assert.True(store.LastPatch?["enable_thinking"]?.GetValue<bool>());
        Assert.False(store.LastPatch?["deepseek_enabled"]?.GetValue<bool>());
        Assert.Equal(RuntimeReasoningSettings.DeepSeekReasonerModel, store.LastPatch?["deepseek_model"]?.GetValue<string>());
        Assert.True(runtimeSettings.Snapshot.ThinkingEnabled);
        Assert.False(runtimeSettings.Snapshot.DeepSeekEnabled);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekReasonerModel, runtimeSettings.Snapshot.DeepSeekModel);
        Assert.Equal("Настройки AI применены сразу и сохранены для следующих запусков.", viewModel.StatusText);
    }

    [Fact]
    public async Task ApplyReasoningSettings_ConfigFailureDoesNotMutateRuntime()
    {
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), runtimeReasoningSettings: runtimeSettings);
        viewModel.LocalThinkingEnabledDraft = true;
        viewModel.DeepSeekEnabledDraft = false;
        viewModel.SelectedDeepSeekModel = viewModel.DeepSeekModelOptions.Single(option => option.Value == RuntimeReasoningSettings.DeepSeekReasonerModel);

        await viewModel.ApplyReasoningSettingsCommand.ExecuteAsync(null);

        Assert.False(runtimeSettings.Snapshot.ThinkingEnabled);
        Assert.True(runtimeSettings.Snapshot.DeepSeekEnabled);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekChatModel, runtimeSettings.Snapshot.DeepSeekModel);
        Assert.Contains("не удалось сохранить", viewModel.StatusText);
    }

    [Fact]
    public async Task QuickThinkingToggle_PersistsOnlyThinkingAndUsesRuntimeImmediately()
    {
        var provider = new FakeReasoningProvider();
        var store = new RecordingConfigStore();
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var viewModel = CreateViewModel(provider, configStore: store, runtimeReasoningSettings: runtimeSettings);
        viewModel.LocalThinkingEnabledDraft = true;
        viewModel.DeepSeekEnabledDraft = false;
        viewModel.SelectedDeepSeekModel = viewModel.DeepSeekModelOptions.Single(option => option.Value == RuntimeReasoningSettings.DeepSeekReasonerModel);
        Assert.Equal("Думать", viewModel.ThinkingToggleText);

        await viewModel.ToggleThinkingCommand.ExecuteAsync(null);

        Assert.Single(store.LastPatch!);
        Assert.True(store.LastPatch!["enable_thinking"]?.GetValue<bool>());
        Assert.True(runtimeSettings.Snapshot.ThinkingEnabled);
        Assert.True(runtimeSettings.Snapshot.DeepSeekEnabled);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekChatModel, runtimeSettings.Snapshot.DeepSeekModel);
        Assert.True(viewModel.LocalThinkingEnabledDraft);
        Assert.Equal("Думать · вкл", viewModel.ThinkingToggleText);

        viewModel.DraftCommand = "объясни рекурсию простыми словами";
        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(provider.LastThinkingEnabled);
    }

    [Fact]
    public async Task QuickThinkingToggle_ConfigFailureDoesNotMutateRuntimeOrDraft()
    {
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), runtimeReasoningSettings: runtimeSettings);

        await viewModel.ToggleThinkingCommand.ExecuteAsync(null);

        Assert.False(runtimeSettings.Snapshot.ThinkingEnabled);
        Assert.False(viewModel.LocalThinkingEnabledDraft);
        Assert.Equal("Думать", viewModel.ThinkingToggleText);
        Assert.Contains("не удалось сохранить", viewModel.StatusText);
    }

    [Fact]
    public async Task DirectChatUsesRuntimeThinkingSettingAfterApply()
    {
        var provider = new FakeReasoningProvider();
        var store = new RecordingConfigStore();
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var viewModel = CreateViewModel(provider, configStore: store, runtimeReasoningSettings: runtimeSettings);
        viewModel.LocalThinkingEnabledDraft = true;

        await viewModel.ApplyReasoningSettingsCommand.ExecuteAsync(null);
        viewModel.DraftCommand = "объясни квантовую запутанность простыми словами";
        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(provider.LastThinkingEnabled);
    }

    [Fact]
    public void ReasoningSettingsInitializeFromPersistedConfiguration()
    {
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["enable_thinking"] = JsonValue.Create(true);
        settings["deepseek_enabled"] = JsonValue.Create(false);
        settings["deepseek_model"] = JsonValue.Create(RuntimeReasoningSettings.DeepSeekReasonerModel);
        var viewModel = CreateViewModel(configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.True(viewModel.LocalThinkingEnabledDraft);
        Assert.False(viewModel.DeepSeekEnabledDraft);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekReasonerModel, viewModel.SelectedDeepSeekModel.Value);
    }

    [Fact]
    public async Task ApplyAppearance_PersistsValidatedLowercaseChoices()
    {
        var store = new RecordingConfigStore();
        using var channel = new DesktopChannel();
        var controller = new DesktopAppearance(channel);
        var viewModel = CreateViewModel(configStore: store, appearanceController: controller);
        viewModel.SelectedAccent = "Iris";
        viewModel.SelectedGray = "Warm";
        viewModel.SelectedCorner = "Large";
        viewModel.SelectedDensity = viewModel.DensityOptions.Single(x => x.Value == "compact");

        await viewModel.ApplyAppearanceCommand.ExecuteAsync(null);

        Assert.Equal("iris", store.LastPatch?["ui_accent"]?.GetValue<string>());
        Assert.Equal("warm", store.LastPatch?["ui_gray"]?.GetValue<string>());
        Assert.Equal("large", store.LastPatch?["ui_corner"]?.GetValue<string>());
        Assert.Equal("compact", store.LastPatch?["ui_density"]?.GetValue<string>());
        Assert.Equal("Оформление применено и сохранено.", viewModel.StatusText);
        controller.ApplyAppearance("violet", "slate", "normal", "comfortable");
    }

    [Fact]
    public void DensityChoice_RestoresFromRestartConfiguration()
    {
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["ui_density"] = "compact";

        var viewModel = CreateViewModel(configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.Equal("compact", viewModel.SelectedDensity.Value);
        Assert.Equal("Компактная", viewModel.SelectedDensity.Label);
    }

    [Fact]
    public async Task ApplyAppearance_DensitySaveFailureIsVisible()
    {
        using var channel = new DesktopChannel();
        var controller = new DesktopAppearance(channel);
        var viewModel = CreateViewModel(configStore: new FailingConfigStore(), appearanceController: controller);
        viewModel.SelectedDensity = viewModel.DensityOptions.Single(x => x.Value == "compact");

        await viewModel.ApplyAppearanceCommand.ExecuteAsync(null);

        Assert.Contains("сохранить конфигурацию не удалось", viewModel.StatusText);
        Assert.Equal("compact", viewModel.SelectedDensity.Value);
        controller.ApplyAppearance("violet", "slate", "normal", "comfortable");
    }

    [Fact]
    public async Task ApplyAppearance_CustomAccentNormalizesAppliesAndPersists()
    {
        var store = new RecordingConfigStore();
        using var channel = new DesktopChannel();
        var controller = new DesktopAppearance(channel);
        var viewModel = CreateViewModel(configStore: store, appearanceController: controller);
        viewModel.CustomAccentHex = "12AB7F";

        await viewModel.ApplyAppearanceCommand.ExecuteAsync(null);

        Assert.Equal("#12ab7f", viewModel.CustomAccentHex);
        Assert.Equal("#12ab7f", store.LastPatch?["ui_custom_accent"]?.GetValue<string>());
        Assert.Contains("свой акцент #12ab7f", viewModel.StatusText);
    }


    [Fact]
    public async Task ApplyAppearance_InvalidCustomAccentDoesNotPersist()
    {
        var store = new RecordingConfigStore();
        using var channel = new DesktopChannel();
        var controller = new DesktopAppearance(channel);
        var viewModel = CreateViewModel(configStore: store, appearanceController: controller);
        viewModel.CustomAccentHex = "not-a-color";

        await viewModel.ApplyAppearanceCommand.ExecuteAsync(null);

        Assert.Null(store.LastPatch);
        Assert.Contains("HEX-цветом RGB", viewModel.StatusText);
    }

    [Fact]
    public async Task HideOnBlurToggle_PersistsWithoutWritingInitialValue()
    {
        var store = new RecordingConfigStore();
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["hide_on_blur"] = true;
        var viewModel = CreateViewModel(
            configStore: store,
            configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.True(viewModel.HideOnBlur);
        Assert.Null(store.LastPatch);

        viewModel.HideOnBlur = false;
        await WaitUntilAsync(() => store.LastPatch is not null, "setting was not persisted");

        Assert.False(store.LastPatch?["hide_on_blur"]?.GetValue<bool>());
        Assert.Contains("оставаться видимым", viewModel.StatusText);
    }


    [Fact]
    public async Task TrustedRootSave_ValidatesCanonicalizesAndPersistsPath()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-trusted-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new RecordingConfigStore();
            var viewModel = CreateViewModel(configStore: store);
            viewModel.TrustedRootPath = root + Path.DirectorySeparatorChar + ".";

            await viewModel.SaveTrustedRootCommand.ExecuteAsync(null);

            var canonical = Artas.Core.Paths.TrustedRoot.Create(root).FullPath;
            Assert.Equal(canonical, store.LastPatch?["trusted_root_path"]?.GetValue<string>());
            Assert.Equal(canonical, viewModel.TrustedRootPath);
            Assert.Contains("сохранена", viewModel.TrustedRootStatus);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TrustedRootSave_RejectsMissingPathWithoutWritingConfig()
    {
        var store = new RecordingConfigStore();
        var viewModel = CreateViewModel(configStore: store);
        viewModel.TrustedRootPath = Path.Combine(Path.GetTempPath(), "artas-missing-" + Guid.NewGuid().ToString("N"));

        await viewModel.SaveTrustedRootCommand.ExecuteAsync(null);

        Assert.Null(store.LastPatch);
        Assert.Contains("не существует", viewModel.TrustedRootStatus);
    }

    [Fact]
    public async Task TrustedRootClear_RemovesPersistedPathOnlyAfterConfigWrite()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-trusted-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = ArtasConfigValidator.CreateDefaults();
            settings["trusted_root_path"] = root;
            var configLoad = new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []);
            var store = new RecordingConfigStore();
            var viewModel = CreateViewModel(configStore: store, configLoad: configLoad);

            Assert.Equal(root, viewModel.TrustedRootPath);
            await viewModel.ClearTrustedRootCommand.ExecuteAsync(null);

            Assert.True(store.LastPatch?.ContainsKey("trusted_root_path"));
            Assert.Null(store.LastPatch?["trusted_root_path"]);
            Assert.Equal(string.Empty, viewModel.TrustedRootPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public async Task Workspace_SaveWritesAtomicallyAndExternalConflictIsNotOverwritten()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-workspace-ui-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "notes.md");
        File.WriteAllText(path, "original");
        try
        {
            var settings = ArtasConfigValidator.CreateDefaults();
            settings["trusted_root_path"] = root;
            var viewModel = CreateViewModel(
                configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []),
                workspaceService: new WorkspaceService(new SafeTextFileStore()));
            await viewModel.ToggleWorkspaceCommand.ExecuteAsync(null);
            var node = Assert.Single(viewModel.WorkspaceNodes);
            viewModel.SelectedWorkspaceNode = node;
            await WaitForWorkspaceFileAsync(viewModel);

            viewModel.WorkspaceEditorText = new string('x', 60001);
            Assert.True(viewModel.IsWorkspaceEditorOverLimit);
            Assert.False(viewModel.CanSaveWorkspaceFile);
            Assert.Contains("лимит", viewModel.WorkspaceEditorStatus);

            viewModel.WorkspaceEditorText = "edited";
            Assert.True(viewModel.IsWorkspaceDirty);
            Assert.True(viewModel.CanSaveWorkspaceFile);
            await viewModel.SaveWorkspaceFileCommand.ExecuteAsync(null);

            Assert.Equal("edited", File.ReadAllText(path));
            Assert.False(viewModel.IsWorkspaceDirty);
            Assert.Contains("сохранён", viewModel.WorkspaceEditorStatus);

            await Task.Delay(20);
            File.WriteAllText(path, "external and longer");
            viewModel.WorkspaceEditorText = "second edit";
            await viewModel.SaveWorkspaceFileCommand.ExecuteAsync(null);

            Assert.Equal("external and longer", File.ReadAllText(path));
            Assert.Contains("изменился вне мини-IDE", viewModel.WorkspaceEditorStatus);
            Assert.True(viewModel.IsWorkspaceDirty);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }



    [Fact]
    public async Task Workspace_AndSettingsAreMutuallyExclusiveToKeepEditorUsable()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-workspace-ui-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "notes.md"), "notes");
        try
        {
            var settings = ArtasConfigValidator.CreateDefaults();
            settings["trusted_root_path"] = root;
            var viewModel = CreateViewModel(
                configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []),
                workspaceService: new WorkspaceService(new SafeTextFileStore()));

            viewModel.ToggleSettingsCommand.Execute(null);
            Assert.True(viewModel.IsSettingsVisible);
            await viewModel.ToggleWorkspaceCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsWorkspaceVisible);
            Assert.False(viewModel.IsSettingsVisible);

            viewModel.ToggleSettingsCommand.Execute(null);
            Assert.True(viewModel.IsSettingsVisible);
            Assert.False(viewModel.IsWorkspaceVisible);

            viewModel.ToggleSettingsCommand.Execute(null);
            await viewModel.ToggleWorkspaceCommand.ExecuteAsync(null);
            var node = Assert.Single(viewModel.WorkspaceNodes);
            viewModel.SelectedWorkspaceNode = node;
            await WaitForWorkspaceFileAsync(viewModel);
            viewModel.WorkspaceEditorText = "unsaved";

            viewModel.ToggleSettingsCommand.Execute(null);

            Assert.True(viewModel.IsWorkspaceVisible);
            Assert.False(viewModel.IsSettingsVisible);
            Assert.True(viewModel.IsWorkspaceDiscardConfirmationVisible);
            await viewModel.ConfirmWorkspaceDiscardCommand.ExecuteAsync(null);
            Assert.False(viewModel.IsWorkspaceVisible);
            Assert.True(viewModel.IsSettingsVisible);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }





    [Fact]
    public async Task ViewModel_CommandCompletionPublishesRealCompanionResult()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-activity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var viewModel = CreateViewModel();
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создай папку alpha";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.True(viewModel.IsCompanionActivityVisible);
            Assert.True(viewModel.IsCompanionActivitySuccess);
            Assert.False(viewModel.IsCompanionActivityBusy);
            Assert.Equal("Команда выполнена", viewModel.CompanionActivityTitle);
            Assert.Contains("1/1", viewModel.CompanionActivityDetail);

            var requested = 0;
            viewModel.ShowPaletteRequested += (_, _) => requested++;
            viewModel.ShowPaletteFromCompanionActivityCommand.Execute(null);

            Assert.Equal(1, requested);
            Assert.False(viewModel.IsCompanionActivityVisible);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_ModelDownloadCompletionPublishesCompanionResult()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-ui-model-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var bytes = CreateModelBytes(4096);
            var artifact = CreateModelArtifact(bytes);
            using var service = new PinnedModelDownloadService(new HttpClient(new StaticModelHandler(bytes)), directory, artifact);
            var viewModel = CreateViewModel(modelDownloadService: service);

            var completion = new TaskCompletionSource<ModelDownloadSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.StateChanged += (_, snapshot) =>
            {
                if (snapshot.Status is ModelDownloadStatus.Done or ModelDownloadStatus.Error)
                {
                    completion.TrySetResult(snapshot);
                }
            };
            service.EnsureStarted();
            var completed = await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(ModelDownloadStatus.Done, completed.Status);
            await WaitUntilAsync(() => viewModel.IsCompanionActivityVisible && viewModel.IsCompanionActivitySuccess, "model download completion was not projected to companion activity");

            Assert.True(viewModel.IsCompanionActivityVisible);
            Assert.True(viewModel.IsCompanionActivitySuccess);
            Assert.Equal("Локальная модель готова", viewModel.CompanionActivityTitle);
            Assert.Contains("Test GGUF", viewModel.CompanionActivityDetail);
            Assert.False(viewModel.HasCompanionActivityProgress);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_CompanionActivityPlaysRealCueTransitions()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-sound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var sounds = new RecordingSoundCuePlayer();
            var viewModel = CreateViewModel(soundCuePlayer: sounds);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создай папку alpha";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Equal([SoundCue.Ready, SoundCue.Done], sounds.Cues);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_DisabledSoundCuesDoNotPlay()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-sound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var sounds = new RecordingSoundCuePlayer();
            var viewModel = CreateViewModel(soundCuePlayer: sounds);
            viewModel.SoundCuesEnabled = false;
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "создай папку alpha";

            await viewModel.SubmitCommand.ExecuteAsync(null);

            Assert.Empty(sounds.Cues);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ViewModel_ExactConfirmationAndCancellationHaveDistinctCues()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "artas-ui-sound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootPath);
        try
        {
            var memory = new JsonLocalMemoryStore(Path.Combine(rootPath, "memory.json"));
            memory.RememberFact("test key", "test value");
            var sounds = new RecordingSoundCuePlayer();
            var viewModel = CreateViewModel(memoryStore: memory, soundCuePlayer: sounds);
            viewModel.TrustedRootPath = rootPath;
            viewModel.DraftCommand = "очисти локальную память";

            await viewModel.SubmitCommand.ExecuteAsync(null);
            viewModel.DismissOrStopCompanionActivityCommand.Execute(null);

            Assert.Equal([SoundCue.Ready, SoundCue.Attention, SoundCue.Cancelled], sounds.Cues);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SoundCuesToggle_PersistsWithoutWritingInitialValue()
    {
        var store = new RecordingConfigStore();
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["sound_cues_enabled"] = true;
        var viewModel = CreateViewModel(
            configStore: store,
            configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.True(viewModel.SoundCuesEnabled);
        Assert.Null(store.LastPatch);

        viewModel.SoundCuesEnabled = false;
        await WaitUntilAsync(() => store.LastPatch is not null, "setting was not persisted");

        Assert.False(store.LastPatch?["sound_cues_enabled"]?.GetValue<bool>());
        Assert.Contains("Звуковые сигналы выключены", viewModel.StatusText);
    }

    [Fact]
    public void TogglePaletteCommand_RaisesRequestWithoutViewKnowledge()
    {
        var viewModel = CreateViewModel();
        var requested = 0;
        viewModel.TogglePaletteRequested += (_, _) => requested++;

        viewModel.TogglePaletteCommand.Execute(null);

        Assert.Equal(1, requested);
    }

    [Fact]
    public void CompanionToggleCommand_RaisesCompanionSpecificRequest()
    {
        var viewModel = CreateViewModel();
        var requested = 0;
        viewModel.CompanionToggleRequested += (_, _) => requested++;

        viewModel.TogglePaletteFromCompanionCommand.Execute(null);

        Assert.Equal(1, requested);
    }

    [Fact]
    public void RequestApplicationExitCommand_RaisesWithoutViewKnowledge()
    {
        var viewModel = CreateViewModel();
        var requested = 0;
        viewModel.ApplicationExitRequested += (_, _) => requested++;

        viewModel.RequestApplicationExitCommand.Execute(null);

        Assert.Equal(1, requested);
    }

    [Fact]
    public async Task CompanionEnabledToggle_PersistsWithoutWritingInitialValue()
    {
        var store = new RecordingConfigStore();
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["companion_enabled"] = true;
        var viewModel = CreateViewModel(
            configStore: store,
            configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.True(viewModel.CompanionEnabled);
        Assert.Null(store.LastPatch);

        viewModel.CompanionEnabled = false;
        await WaitUntilAsync(() => store.LastPatch is not null, "setting was not persisted");

        Assert.False(store.LastPatch?["companion_enabled"]?.GetValue<bool>());
        Assert.Contains("выключен", viewModel.StatusText);
    }

    [Fact]
    public async Task CompanionMotionToggle_PersistsWithoutWritingInitialValue()
    {
        var store = new RecordingConfigStore();
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["companion_motion_enabled"] = true;
        var viewModel = CreateViewModel(
            configStore: store,
            configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.True(viewModel.CompanionMotionEnabled);
        Assert.Null(store.LastPatch);

        viewModel.CompanionMotionEnabled = false;
        await WaitUntilAsync(() => store.LastPatch is not null, "setting was not persisted");

        Assert.False(store.LastPatch?["companion_motion_enabled"]?.GetValue<bool>());
        Assert.Contains("Анимация компаньона выключена", viewModel.StatusText);
    }

    [Fact]
    public async Task CompanionPositionCommand_PersistsOnlyCanonicalPosition()
    {
        var store = new RecordingConfigStore();
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["companion_position"] = "100,200";
        var viewModel = CreateViewModel(
            configStore: store,
            configLoad: new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, settings, []));

        Assert.Equal("100,200", viewModel.CompanionPosition);

        viewModel.PersistCompanionPositionCommand.Execute("not-a-position");
        await Task.Delay(30);
        Assert.Null(store.LastPatch);
        Assert.Equal("100,200", viewModel.CompanionPosition);

        viewModel.PersistCompanionPositionCommand.Execute("-2147483648,0");
        await Task.Delay(30);
        Assert.Null(store.LastPatch);
        Assert.Equal("100,200", viewModel.CompanionPosition);

        viewModel.PersistCompanionPositionCommand.Execute("300,400");
        await WaitUntilAsync(() => store.LastPatch is not null, "setting was not persisted");

        Assert.Equal("300,400", viewModel.CompanionPosition);
        Assert.Equal("300,400", store.LastPatch?["companion_position"]?.GetValue<string>());
    }


    private sealed class BlockingToolAction(string tool) : IToolAction
    {
        public ToolDefinition Definition { get; } = new(tool, "blocking test double", ToolRiskLevel.ReadOnly, false, false, false);

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) => Task.FromResult(ToolValidationResult.Allowed());

        public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return ToolExecutionResult.Success("blocking step completed");
        }
    }

    private sealed class CallbackToolAction(string tool, Action callback) : IToolAction
    {
        public ToolDefinition Definition { get; } = new(tool, "callback test double", ToolRiskLevel.ReadOnly, false, false, false);

        public List<string> TrustedRoots { get; } = [];

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) => Task.FromResult(ToolValidationResult.Allowed());

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
        {
            TrustedRoots.Add(request.TrustedRoot?.FullPath ?? string.Empty);
            callback();
            return Task.FromResult(ToolExecutionResult.Success("callback step completed"));
        }
    }

    private sealed class FakeSemanticScreenContextProvider(ScreenSemanticSnapshot snapshot) : ISemanticScreenContextProvider
    {
        public int CaptureCount { get; private set; }

        public Task<ScreenSemanticSnapshot> CaptureAsync(int maxElements, CancellationToken cancellationToken)
        {
            CaptureCount++;
            return Task.FromResult(snapshot);
        }
    }

    private sealed class FakeReasoningProvider : IReasoningProvider
    {
        private readonly string[] _responses;
        private int _index;

        public FakeReasoningProvider(params string[] responses)
        {
            _responses = responses.Length == 0 ? ["тестовый ответ"] : responses;
        }

        public string? LastPrompt { get; private set; }

        public int RequestCount { get; private set; }

        public bool LastContainsMemoryContext { get; private set; }

        public bool LastThinkingEnabled { get; private set; }

        public ReasoningMode LastPreferredMode { get; private set; }

        public bool LastLocalFallbackAllowed { get; private set; }

        public ReasoningMode Mode => ReasoningMode.Api;

        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastPrompt = request.Prompt;
            LastContainsMemoryContext = request.ContainsMemoryContext;
            LastThinkingEnabled = request.ThinkingEnabled;
            LastPreferredMode = request.PreferredMode;
            LastLocalFallbackAllowed = request.LocalFallbackAllowed;
            var response = _responses[Math.Min(_index++, _responses.Length - 1)];
            return Task.FromResult(new ReasoningResponse(response, ReasoningMode.Api, "fake", true, 1, 1, 2, 0.000001m));
        }
    }

    private sealed class FakeGlobalHotkeyService : IGlobalHotkeyService
    {
#pragma warning disable CS0067
        public event EventHandler? ToggleWindowRequested;

        public event EventHandler? StateChanged;

        public event EventHandler? PushToTalkStarted;

        public event EventHandler? PushToTalkEnded;
#pragma warning restore CS0067

        public bool IsRunning { get; set; }

        public bool IsPaused { get; private set; }

        public string SpecText { get; private set; } = "ctrl+alt+space";

        public string PushToTalkSpecText { get; private set; } = "ctrl+shift+space";

        public string? LastError { get; set; }

        public void Start()
        {
        }

        public void SetPaused(bool paused) => IsPaused = paused;

        public bool PushToTalkEnabled { get; private set; } = true;

        public void SetPushToTalkEnabled(bool enabled) => PushToTalkEnabled = enabled;

        public bool TryUpdateHotkey(Artas.Core.Hotkeys.HotkeySpec spec, string specText, out string? errorMessage)
        {
            SpecText = specText;
            errorMessage = null;
            return true;
        }

        public bool TryUpdatePushToTalkHotkey(Artas.Core.Hotkeys.HotkeySpec spec, string specText, out string? errorMessage)
        {
            PushToTalkSpecText = specText;
            errorMessage = null;
            return true;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeToolAction(string toolName) : IToolAction
    {
        public ToolDefinition Definition { get; } = new(toolName, "fake", ToolRiskLevel.LocalMutation, false, true, false);

        public int ExecuteCount { get; private set; }

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) => Task.FromResult(ToolValidationResult.Allowed());

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
        {
            ExecuteCount++;
            return Task.FromResult(ToolExecutionResult.Success("fake executed"));
        }
    }

    private sealed class FakeProcessController(params IReadOnlyList<Artas.Automation.Contracts.ProcessIdentity> processes) : Artas.Automation.Contracts.IProcessController
    {
        public bool IsProcessControlAvailable { get; init; } = true;
        public Artas.Automation.Contracts.ProcessIdentity? Terminated { get; private set; }

        public bool IsOwnedByCurrentUser(Artas.Automation.Contracts.ProcessIdentity process) => true;

        public Task<IReadOnlyList<Artas.Automation.Contracts.ProcessIdentity>> ListProcessesAsync(CancellationToken cancellationToken) => Task.FromResult(processes);

        public Task<bool> TerminateAsync(Artas.Automation.Contracts.ProcessIdentity process, CancellationToken cancellationToken)
        {
            Terminated = process;
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingSoundCuePlayer : ISoundCuePlayer
    {
        private readonly object _sync = new();
        private readonly List<SoundCue> _cues = [];

        public IReadOnlyList<SoundCue> Cues
        {
            get
            {
                lock (_sync)
                {
                    return _cues.ToArray();
                }
            }
        }

        public Task WarmAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Play(SoundCue cue)
        {
            lock (_sync)
            {
                _cues.Add(cue);
            }
        }
    }

    private sealed class FailingConfigStore : IArtasConfigStore
    {
        public Task<ArtasConfigLoadResult> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, ArtasConfigValidator.CreateDefaults(), []));

        public Task SavePatchAsync(IReadOnlyDictionary<string, JsonNode?> patch, CancellationToken cancellationToken) =>
            throw new IOException("simulated config write failure");
    }

    private sealed class RecordingConfigStore : IArtasConfigStore
    {
        public IReadOnlyDictionary<string, JsonNode?>? LastPatch { get; private set; }

        public int SaveCount { get; private set; }

        public Task<ArtasConfigLoadResult> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ArtasConfigLoadResult(ArtasConfigLoadStatus.Valid, ArtasConfigValidator.CreateDefaults(), []));

        public Task SavePatchAsync(IReadOnlyDictionary<string, JsonNode?> patch, CancellationToken cancellationToken)
        {
            LastPatch = patch;
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException(description);
    }

    private static async Task WaitForWorkspaceFileAsync(MainWindowViewModel viewModel)
    {
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            if (!viewModel.IsWorkspaceFileLoading && !string.IsNullOrWhiteSpace(viewModel.WorkspaceEditorMeta))
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("Workspace file did not open in the test window.");
    }

    private static OperatorConfirmationSnapshot CreateDeleteConfirmation(string exactText) => OperatorConfirmationProjector.ForToolConfirmation(
        "delete_path",
        new ToolDefinition("delete_path", "delete path", ToolRiskLevel.Destructive, UsesNetwork: false, TouchesFiles: true, CanInjectInput: false),
        new ToolConfirmationFacts(
            Target: "exactly-this.txt",
            TargetPaths: ["exactly-this.txt"],
            ItemCount: 1,
            ByteCount: 128,
            Irreversible: true,
            PartialMutationPossible: false),
        "exactly-this.txt",
        exactText,
        OperatorConfirmationOrigin.DirectCommand);

    private sealed class BlockingSpeechService : ITextToSpeechService
    {
        private readonly TaskCompletionSource _interrupted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _active;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool InterruptCalled { get; private set; }
        public bool IsEnabled => true;
        public int DefaultRate => 0;
        public bool HasPendingOrActiveSpeech => _active;

        public SpeechCapability GetCapability() => new(true, "blocking", null);

        public async Task<SpeechSynthesisResult> SpeakAsync(string text, int? rate = null, CancellationToken cancellationToken = default)
        {
            _active = true;
            Started.TrySetResult();
            try
            {
                await _interrupted.Task.WaitAsync(cancellationToken);
                return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "cancelled", "blocking");
            }
            finally
            {
                _active = false;
            }
        }

        public void SetEnabled(bool enabled)
        {
        }

        public void SetDefaultRate(int rate)
        {
        }

        public void Interrupt()
        {
            InterruptCalled = true;
            _interrupted.TrySetResult();
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeVoiceInputService : IVoiceInputService
    {
#pragma warning disable CS0067
        public event EventHandler? StateChanged;

        public event EventHandler? AutoStopRequested;
#pragma warning restore CS0067

        public VoiceInputPhase Phase { get; private set; } = VoiceInputPhase.Idle;
        public bool IsEnabled { get; private set; } = true;
        public bool AutoStopEnabled { get; private set; } = true;
        public bool HasVoiceActivity => Phase is VoiceInputPhase.Recording or VoiceInputPhase.Transcribing;
        public double InputLevel => 0;
        public string ConfiguredInputDeviceName { get; private set; } = string.Empty;
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int CancelCalls { get; private set; }
        public VoiceInputResult NextResult { get; set; } = new(VoiceInputResultStatus.Empty, "empty");

        public void SetEnabled(bool enabled)
        {
            IsEnabled = enabled;
            Phase = enabled ? VoiceInputPhase.Idle : VoiceInputPhase.Disabled;
        }

        public void SetAutoStopEnabled(bool enabled) => AutoStopEnabled = enabled;

        public VoiceInputCapability GetCapability() => new(IsEnabled, "fake-microphone", "fake-whisper", true, "Fake Whisper", IsEnabled ? null : "disabled");

        public IReadOnlyList<AudioInputDeviceInfo> ListInputDevices() => [new("fake", true, false)];

        public bool TrySetInputDevice(string deviceName, out string? errorMessage)
        {
            ConfiguredInputDeviceName = deviceName;
            errorMessage = null;
            return true;
        }

        public Task<VoiceInputStartResult> StartCaptureAsync(CancellationToken cancellationToken = default)
        {
            StartCalls++;
            Phase = VoiceInputPhase.Recording;
            return Task.FromResult(new VoiceInputStartResult(true, "listening", "fake-microphone"));
        }

        public Task<VoiceInputResult> StopAndTranscribeAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            Phase = VoiceInputPhase.Idle;
            return Task.FromResult(NextResult);
        }

        public void Cancel()
        {
            CancelCalls++;
            Phase = VoiceInputPhase.Idle;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeSpeechRecognitionModelSelection : ISpeechRecognitionModelSelection
    {
        public event EventHandler? SelectionChanged;
        public string RequestedModelKey { get; private set; } = "tiny";
        public string EffectiveModelKey { get; private set; } = "tiny";
        public int Calls { get; private set; }
        public int SuccessfulSwitches { get; private set; }

        public bool TrySetModel(string key, out string? errorMessage)
        {
            Calls++;
            if (key is not ("auto" or "tiny" or "base" or "small"))
            {
                errorMessage = "unknown model";
                return false;
            }

            RequestedModelKey = key;
            EffectiveModelKey = key == "auto" ? "tiny" : key;
            SuccessfulSwitches++;
            errorMessage = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }

    private sealed class FakeSpeechRecognitionModelStore : ISpeechRecognitionModelStore
    {
        public event EventHandler<SpeechModelDownloadSnapshot>? StateChanged;
        public SpeechModelDownloadSnapshot Snapshot { get; private set; } = new(SpeechModelDownloadStatus.Idle, "test", "Test Whisper", 0, 100, "idle");
        public SpeechRecognitionModelArtifact Artifact { get; } = new("test", "test", "Test Whisper", "test.bin", "https://example.test/test.bin", 1, new string('0', 64));
        public int CancelCalls { get; private set; }

        public void SetSnapshot(SpeechModelDownloadSnapshot snapshot)
        {
            Snapshot = snapshot;
            StateChanged?.Invoke(this, snapshot);
        }

        public bool TryGetReadyModelPath(out string path, out string? validationError)
        {
            path = string.Empty;
            validationError = "missing";
            return false;
        }

        public bool EnsureStarted(bool userInitiated = false) => false;

        public void Cancel() => CancelCalls++;

        public void Dispose()
        {
        }
    }

    private sealed class FakePiperVoiceLibrary : IPiperVoiceLibrary
    {
        private readonly List<PiperVoiceProfile> _voices = [];

        public Task<IReadOnlyList<PiperVoiceProfile>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PiperVoiceProfile>>(_voices.ToArray());

        public Task<PiperVoiceMutationResult> ImportAsync(string displayName, string modelPath, CancellationToken cancellationToken)
        {
            var existing = _voices.FirstOrDefault(voice => string.Equals(voice.ModelPath, modelPath, StringComparison.Ordinal));
            if (existing is not null)
            {
                return Task.FromResult(new PiperVoiceMutationResult(true, "already imported", existing));
            }

            var profile = new PiperVoiceProfile("voice-" + (_voices.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), displayName, modelPath, 4, DateTimeOffset.UtcNow);
            _voices.Add(profile);
            return Task.FromResult(new PiperVoiceMutationResult(true, "imported", profile));
        }

        public Task<PiperVoiceMutationResult> RemoveAsync(string id, CancellationToken cancellationToken)
        {
            var profile = _voices.FirstOrDefault(voice => voice.Id == id);
            if (profile is null)
            {
                return Task.FromResult(new PiperVoiceMutationResult(false, "missing"));
            }

            _voices.Remove(profile);
            return Task.FromResult(new PiperVoiceMutationResult(true, "removed", profile));
        }
    }

    private sealed class FakeSpeechService : ITextToSpeechService, IPiperSpeechConfigurator
    {
        public int Calls { get; private set; }
        public string? LastText { get; private set; }
        public PiperSpeechConfigurationResult NextConfigurationResult { get; set; } = new(true, "configured");
        public string? ConfiguredPiperExecutable { get; private set; }
        public string? ConfiguredPiperModel { get; private set; }

        public SpeechCapability GetCapability() => new(true, "fake", null);

        public Task<SpeechSynthesisResult> SpeakAsync(string text, int? rate = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastText = SpeechTextPreparer.Prepare(text).Text;
            return Task.FromResult(new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "spoken", "fake"));
        }

        public bool IsEnabled { get; private set; } = true;

        public int DefaultRate { get; private set; }

        public bool HasPendingOrActiveSpeech => false;

        public void SetEnabled(bool enabled) => IsEnabled = enabled;

        public void SetDefaultRate(int rate) => DefaultRate = Math.Clamp(rate, -10, 10);

        public PiperSpeechConfigurationResult ConfigurePiperSpeech(string executablePath, string voiceModelPath)
        {
            if (!NextConfigurationResult.Success)
            {
                return NextConfigurationResult;
            }

            ConfiguredPiperExecutable = executablePath;
            ConfiguredPiperModel = voiceModelPath;
            return NextConfigurationResult;
        }

        public void Interrupt()
        {
        }

        public void Dispose()
        {
        }
    }

    private static MainWindowViewModel CreateViewModel(IReasoningProvider? reasoningProvider = null, bool autonomous = false, Artas.AI.DeepSeek.SessionDeepSeekCredentialProvider? credentialProvider = null, Artas.Core.Memory.ILocalMemoryStore? memoryStore = null, IArtasConfigStore? configStore = null, IAppearanceSettingsController? appearanceController = null, IGlobalHotkeyService? globalHotkeyService = null, ArtasConfigLoadResult? configLoad = null, PinnedModelDownloadService? modelDownloadService = null, ISoundCuePlayer? soundCuePlayer = null, PrivacyGateway? privacyGateway = null, RuntimeModelSettings? runtimeModelSettings = null, HardwareSnapshot? hardwareSnapshot = null, RuntimeReasoningSettings? runtimeReasoningSettings = null, IPrivacyAuditEventReader? privacyAuditReader = null, Artas.Core.Tasks.ITaskHistoryStore? taskHistoryStore = null, Artas.Core.Workspace.IWorkspaceService? workspaceService = null, Artas.Automation.Contracts.IProcessController? processController = null, IEnumerable<IToolAction>? additionalActions = null, ISemanticScreenContextProvider? semanticScreenContextProvider = null, OperatorRouteStateStore? operatorRouteStateStore = null, Artas.Core.Tasks.ICommandQueueStore? commandQueueStore = null, Artas.Core.Memory.AutomaticMemoryState? automaticMemoryState = null, ICustomCommandService? customCommandService = null, ITextToSpeechService? textToSpeechService = null, Artas.Core.Audio.IVoiceInputService? voiceInputService = null, Artas.Core.Audio.ISpeechRecognitionModelStore? speechModelStore = null, Artas.Core.Audio.ISpeechRecognitionModelSelection? speechModelSelection = null, IPiperVoiceLibrary? piperVoiceLibrary = null)
    {
        var files = new SafeTextFileStore();
        var actions = new List<IToolAction>
        {
            new CreateFolderToolAction(),
            new CreateFileToolAction(),
            new ReadTextFileToolAction(files),
            new ListDirectoryToolAction(),
            new AppendFileToolAction(files),
            new ReplaceInFileToolAction(files),
            new CopyPathToolAction(),
            new MovePathToolAction(),
            new DeletePathToolAction(),
        };
        if (memoryStore is not null)
        {
            actions.Add(new RememberFactToolAction(memoryStore));
            actions.Add(new RecallMemoryToolAction(memoryStore));
            actions.Add(new ForgetFactToolAction(memoryStore));
            actions.Add(new ClearMemoryToolAction(memoryStore));
        }

        if (processController is not null)
        {
            actions.Add(new TerminateProcessToolAction(processController));
        }

        if (additionalActions is not null)
        {
            actions.AddRange(additionalActions);
        }

        automaticMemoryState ??= new Artas.Core.Memory.AutomaticMemoryState();
        var dispatcher = new ToolDispatcher(actions);
        return new MainWindowViewModel(
            new DeterministicCommandOrchestrator(dispatcher),
            reasoningProvider,
            configLoad: configLoad,
            autonomous ? new AutonomousCommandOrchestrator(dispatcher, reasoningProvider!, stateVerifier: new AutonomousStateVerifier(), semanticScreenContextProvider: semanticScreenContextProvider, automaticMemoryState: automaticMemoryState) : null,
            credentialProvider,
            modelDownloadService,
            memoryStore: memoryStore,
            configStore: configStore,
            appearanceController: appearanceController,
            globalHotkeyService: globalHotkeyService,
            soundCuePlayer: soundCuePlayer,
            privacyGateway: privacyGateway,
            runtimeModelSettings: runtimeModelSettings,
            hardwareSnapshot: hardwareSnapshot,
            runtimeReasoningSettings: runtimeReasoningSettings,
            privacyAuditReader: privacyAuditReader,
            taskHistoryStore: taskHistoryStore,
            workspaceService: workspaceService,
            operatorRouteStateStore: operatorRouteStateStore,
            commandQueueStore: commandQueueStore,
            automaticMemoryState: automaticMemoryState,
            customCommandService: customCommandService,
            textToSpeechService: textToSpeechService,
            voiceInputService: voiceInputService,
            speechModelStore: speechModelStore,
            speechModelSelection: speechModelSelection,
            piperVoiceLibrary: piperVoiceLibrary);
    }

    private static PinnedModelArtifact CreateModelArtifact(byte[] bytes) =>
        new(
            "test-model",
            1,
            "Test GGUF",
            "test",
            "test-model.gguf",
            "https://example.invalid/test-model.gguf",
            bytes.Length,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            0.8,
            true);

    private static byte[] CreateModelBytes(int size)
    {
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("GGUF"));
            writer.Write(3u);
            writer.Write(0UL);
            writer.Write(5UL);
            WriteStringValue(writer, "general.architecture", "llama");
            WriteStringValue(writer, "general.name", "Test Model");
            WriteUInt64Value(writer, "general.parameter_count", 800_000_000UL);
            WriteUInt32Value(writer, "llama.context_length", 4096u);
            WriteUInt32Value(writer, "llama.block_count", 32u);
        }

        output.SetLength(size);
        return output.ToArray();
    }

    private static void WriteKey(BinaryWriter writer, string key, uint type)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
        writer.Write(type);
    }

    private static void WriteStringValue(BinaryWriter writer, string key, string value)
    {
        WriteKey(writer, key, 8);
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteUInt32Value(BinaryWriter writer, string key, uint value)
    {
        WriteKey(writer, key, 4);
        writer.Write(value);
    }

    private static void WriteUInt64Value(BinaryWriter writer, string key, ulong value)
    {
        WriteKey(writer, key, 10);
        writer.Write(value);
    }

    private sealed class MemorySecureCredentialStore : ISecureCredentialStore
    {
        public string BackendName => "memory-test";

        public bool IsAvailable => true;

        public string? StoredValue { get; private set; }

        public ISecureCredentialStore.ReadResult Read(string key) =>
            StoredValue is null ? ISecureCredentialStore.ReadResult.NotFound() : ISecureCredentialStore.ReadResult.Found(StoredValue);

        public bool TryWrite(string key, string value, out string failure)
        {
            StoredValue = value;
            failure = string.Empty;
            return true;
        }

        public bool TryDelete(string key, out string failure)
        {
            StoredValue = null;
            failure = string.Empty;
            return true;
        }
    }

    private sealed class StaticModelHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
            });
    }


}
