using Artas.AI.Contracts;
using Artas.AI.DeepSeek;
using Artas.AI.Providers;
using Artas.AI.Runtime;
using Artas.AI.Usage;
using Artas.Automation;
using Artas.Engine.Services;
using Artas.Core.Audio;
using Artas.Core.Clipboard;
using Artas.Core.Files;
using Artas.Core.Privacy;
using Artas.Core.Skills;
using Artas.Core.SystemStatus;
using Artas.Core.Tools;
using Artas.Automation.Windows;
using Artas.Execution.Contracts;
using Artas.Execution.Guards;
using Artas.Execution.Orchestration;
using Artas.Execution.ProjectChat;
using Artas.Execution.Reasoning;
using Artas.Execution.Shell;
using Artas.Execution.SystemStatus;
using Artas.Execution.Applications;
using Artas.Execution.Tools;
using Artas.Execution.Hardware;
using Artas.Execution.Models;
using Artas.Core.Hardware;
using Artas.Core.Hotkeys;
using Artas.Core.Integrations;
using Artas.Core.Models;
using Artas.Core.Memory;
using Artas.Infrastructure.Audio;
using Artas.Infrastructure.Configuration;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Instance;
using Artas.Infrastructure.Privacy;
using Artas.Infrastructure.Security;
using Artas.Infrastructure.Skills;
using Artas.Integrations;
using Artas.Integrations.Contracts;
using Artas.Perception.Contracts;
using Artas.Perception.Windows;
using Artas.Perception.Tools;
using Artas.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Artas.Engine;

internal sealed class CompositionRoot(DesktopChannel channel, int desktopPid) : IDisposable
{
    private ServiceProvider? _services;
    private DesktopPreparation? _preparation;

    public void Initialize()
    {
        var appearanceController = new DesktopAppearance(channel);
        var configStore = ArtasConfigStore.ForCurrentUser();
        var configLoad = configStore.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        appearanceController.ApplyAppearance(
            configLoad.Settings["ui_accent"]?.GetValue<string>() ?? "violet",
            configLoad.Settings["ui_gray"]?.GetValue<string>() ?? "slate",
            configLoad.Settings["ui_corner"]?.GetValue<string>() ?? "normal",
            configLoad.Settings["ui_density"]?.GetValue<string>() ?? "comfortable");
        if (configLoad.Settings["ui_custom_accent"]?.GetValue<string>() is { Length: > 0 } customAccent)
        {
            appearanceController.TryApplyCustomAccent(customAccent);
        }
        var secureCredentialStore = SecureCredentialStoreFactory.Create();
        var credentialProvider = new SessionDeepSeekCredentialProvider(secureCredentialStore);
        var hardwareSnapshot = HardwareCapabilityDetector.CaptureAsync(CancellationToken.None).GetAwaiter().GetResult();
        // Desktop users install weights explicitly, including on upgraded profiles.
        var requestedSpeechModelKey = configLoad.Settings["stt_model"]?.GetValue<string>() ?? "auto";
        var contextSizeWasFactory = configLoad.Settings["context_size"]?.GetValue<int>() is 0 or 8192;
        var gpuLayersWereFactory = configLoad.Settings["gpu_layers"]?.GetValue<int>() is -1 or 99;
        var adaptiveHardwareProfile = HardwareProfileAdvisor.Recommend(hardwareSnapshot);
        HardwareSettingsAdapter.ApplyAdaptiveDefaults(configLoad.Settings, adaptiveHardwareProfile);
        var dataDirectory = ArtasConfigStore.UserDataDirectory();
        var configuredModelPath = configLoad.Settings["model_path"]?.GetValue<string>()?.Trim() ?? string.Empty;
        var manualModelSelection = string.Equals(configLoad.Settings["model_selection_mode"]?.GetValue<string>(), "manual", StringComparison.OrdinalIgnoreCase) || configuredModelPath.Length != 0;
        var startupModelArtifacts = PinnedModelCatalog.StartupArtifacts(hardwareSnapshot, manualModelSelection);
        var desktopDirectory = Artas.Core.Paths.ArtasPaths.ModelRoot(dataDirectory);
        var downloadedModelsDirectory = ModelStoragePathResolver.ResolveDownloadedModelsDirectory(dataDirectory, desktopDirectory, OperatingSystem.IsWindows());
        var modelDirectories = new List<string> { downloadedModelsDirectory };
        if (configuredModelPath.Length != 0)
        {
            try
            {
                var configuredDirectory = Path.GetDirectoryName(Path.GetFullPath(configuredModelPath));
                if (!string.IsNullOrWhiteSpace(configuredDirectory))
                {
                    modelDirectories.Add(configuredDirectory);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
            }
        }

        var localModels = GgufModelInventory.DiscoverAsync(modelDirectories, CancellationToken.None).GetAwaiter().GetResult();
        var selectedModel = ModelSettingsAdapter.Apply(configLoad.Settings, hardwareSnapshot, adaptiveHardwareProfile, localModels, contextSizeWasFactory, gpuLayersWereFactory, dataDirectory);
        var localModelInventory = new LocalModelInventorySnapshot(localModels, selectedModel);
        var services = new ServiceCollection();
        services.AddSingleton(configStore);
        services.AddSingleton<Artas.Core.Configuration.IArtasConfigStore>(configStore);
        services.AddSingleton(configLoad);
        services.AddSingleton(configLoad.Settings);
        services.AddSingleton(new RuntimeModelSettings(configLoad.Settings));
        services.AddSingleton(new RuntimeReasoningSettings(configLoad.Settings));
        services.AddSingleton(hardwareSnapshot);
        services.AddSingleton(adaptiveHardwareProfile);
        services.AddSingleton(localModelInventory);
        services.AddSingleton<ISafeTextFileStore, SafeTextFileStore>();
        services.AddSingleton<Artas.Core.Workspace.IWorkspaceService>(provider => new Artas.Infrastructure.Workspace.WorkspaceService(provider.GetRequiredService<ISafeTextFileStore>()));
        var privacyAuditStore = new JsonLinesPrivacyAuditSink(Path.Combine(dataDirectory, "privacy.jsonl"));
        services.AddSingleton<IPrivacyAuditSink>(privacyAuditStore);
        services.AddSingleton<Artas.Core.Privacy.IPrivacyAuditEventReader>(privacyAuditStore);
        services.AddSingleton<OperatorRouteStateStore>();
        services.AddSingleton(provider =>
        {
            var gateway = PrivacyGateway.FromConfig(provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>(), provider.GetRequiredService<IPrivacyAuditSink>());
            provider.GetRequiredService<OperatorRouteStateStore>().Attach(gateway);
            return gateway;
        });
        services.AddSingleton<ApplicationVisibilityState>();
        services.AddSingleton(new InstanceActivationServer(ArtasInstanceNaming.ActivationPipeName(dataDirectory)));
        services.AddSingleton<Artas.Presentation.Services.IAppearanceSettingsController>(appearanceController);
        var toggleHotkeyText = configLoad.Settings["hotkey_toggle_window"]?.GetValue<string>() ?? "ctrl+alt+space";
        var pushToTalkHotkeyText = configLoad.Settings["hotkey_push_to_talk"]?.GetValue<string>() ?? "ctrl+shift+space";
        services.AddSingleton<Artas.Presentation.Services.IGlobalHotkeyService>(new SharpHookGlobalHotkeyService(
            HotkeySpec.Parse(toggleHotkeyText),
            toggleHotkeyText,
            HotkeySpec.Parse(pushToTalkHotkeyText),
            pushToTalkHotkeyText));
        services.AddSingleton<Artas.Core.Audio.ISoundCuePlayer>(new PlatformSoundCuePlayer(Path.Combine(dataDirectory, "sounds")));
        services.AddSingleton<Artas.Core.Security.ISecureCredentialStore>(secureCredentialStore);
        services.AddSingleton(credentialProvider);
        services.AddSingleton<IDeepSeekCredentialProvider>(credentialProvider);
        services.AddSingleton(provider => new ApiProviderCatalog(configLoad.Settings, configStore, secureCredentialStore, credentialProvider));
        services.AddSingleton(new ProviderUsageTracker(Path.Combine(dataDirectory, "provider_usage.json")));
        services.AddHttpClient(nameof(DeepSeekReasoningProvider))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(nameof(LocalLlamaReasoningProvider))
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(nameof(PinnedModelDownloadService))
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(nameof(SpeechRecognitionModelStore))
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHttpClient(nameof(VoiceCenter))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(90));
        services.AddSingleton(provider => new PinnedModelDownloadService(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(PinnedModelDownloadService)),
            dataDirectory,
            startupModelArtifacts,
            privacyGateway: provider.GetRequiredService<PrivacyGateway>(),
            modelsDirectory: downloadedModelsDirectory));
        services.AddSingleton(provider => new DesktopModels(hardwareSnapshot, localModelInventory, downloadedModelsDirectory,
            dataDirectory, provider.GetRequiredService<PinnedModelDownloadService>()));
        services.AddSingleton<ILocalModelManager>(provider => new LocalModelManager(
            provider.GetRequiredService<PinnedModelDownloadService>(),
            provider.GetRequiredService<HardwareSnapshot>()));
        services.AddSingleton(provider => new LlamaRuntimeInstaller(provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(LocalLlamaReasoningProvider))));
        services.AddSingleton(provider => new SpeechRecognitionModelManager(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(SpeechRecognitionModelStore)),
            Path.Combine(downloadedModelsDirectory, "whisper"),
            requestedSpeechModelKey,
            adaptiveHardwareProfile,
            configLoad.Settings["stt_device"]?.GetValue<string>() ?? "cpu",
            TimeSpan.FromSeconds(Math.Clamp(configLoad.Settings["stt_unload_after"]?.GetValue<int>() ?? 180, 0, 86400)),
            modelDownloadAllowed: true));
        services.AddSingleton<ISpeechRecognitionModelStore>(provider => provider.GetRequiredService<SpeechRecognitionModelManager>());
        services.AddSingleton<ISpeechTranscriber>(provider => provider.GetRequiredService<SpeechRecognitionModelManager>());
        services.AddSingleton<ISpeechRecognitionModelSelection>(provider => provider.GetRequiredService<SpeechRecognitionModelManager>());
        services.AddSingleton<IVoiceInputService>(provider =>
        {
            var inputDevice = configLoad.Settings["audio_input_device"]?.GetValue<string>()?.Trim() ?? string.Empty;
            var backends = new List<IMicrophoneCaptureBackend>();
            if (OperatingSystem.IsWindows())
            {
                backends.Add(new WindowsWaveInMicrophoneCaptureBackend(inputDevice));
            }

            if (backends.Count == 0)
            {
                backends.Add(new UnsupportedMicrophoneCaptureBackend(System.Runtime.InteropServices.RuntimeInformation.OSDescription));
            }

            return new PlatformVoiceInputService(
                backends,
                provider.GetRequiredService<ISpeechTranscriber>(),
                enabled: configLoad.Settings["voice_push_to_talk"]?.GetValue<bool>() is not false,
                autoStopEnabled: configLoad.Settings["voice_auto_stop"]?.GetValue<bool>() is not false);
        });
        services.AddSingleton(provider => new LocalLlamaReasoningProvider(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(LocalLlamaReasoningProvider)),
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>(),
            provider.GetRequiredService<LlamaRuntimeInstaller>(),
            Path.Combine(dataDirectory, "runtime-download"),
            provider.GetRequiredService<PinnedModelDownloadService>(),
            isWindowVisible: () => provider.GetRequiredService<ApplicationVisibilityState>().IsWindowVisible,
            runtimeModelSettings: provider.GetRequiredService<RuntimeModelSettings>(),
            hardwareSnapshot: provider.GetRequiredService<HardwareSnapshot>()));
        services.AddSingleton<Artas.AI.Contracts.ILocalReasoningProvider>(provider => provider.GetRequiredService<LocalLlamaReasoningProvider>());
        services.AddSingleton(provider => new DeepSeekReasoningProvider(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(DeepSeekReasoningProvider)),
            provider.GetRequiredService<PrivacyGateway>(),
            provider.GetRequiredService<ProviderUsageTracker>(),
            provider.GetRequiredService<IDeepSeekCredentialProvider>(),
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>(),
            provider.GetRequiredService<RuntimeReasoningSettings>(),
            provider.GetRequiredService<ApiProviderCatalog>()));
        services.AddSingleton<IReasoningProvider>(provider => new HybridReasoningProvider(
            provider.GetRequiredService<LocalLlamaReasoningProvider>(),
            provider.GetRequiredService<DeepSeekReasoningProvider>(),
            provider.GetRequiredService<PrivacyGateway>(),
            provider.GetRequiredService<RuntimeReasoningSettings>(),
            provider.GetRequiredService<OperatorRouteStateStore>()));
        services.AddSingleton<IProjectChatService>(provider => new ProjectChatService(
            provider.GetRequiredService<Artas.Core.Workspace.IWorkspaceService>(),
            new DesktopProjectProvider(provider.GetRequiredService<IReasoningProvider>()),
            configLoad.Settings["project_chat_persist"]?.GetValue<bool>() is true
                ? new JsonProjectChatConversationStore(Path.Combine(dataDirectory, "project_chat_conversations.json"))
                : null));
        services.AddSingleton<IDesktopLauncher, DesktopLauncher>();
        services.AddSingleton<IShellCommandGuard, ShellCommandGuard>();
        services.AddSingleton<ISandboxedShellExecutor, WindowsShellCommandExecutor>();
        services.AddSingleton<ITerminalSessionService, WindowsTerminalSessionService>();
        services.AddSingleton<ISystemStatusProvider, SystemStatusProvider>();
        services.AddSingleton<INetworkStatusProbe, HttpNetworkStatusProbe>();
        services.AddSingleton<IVolumeController, WindowsVolumeController>();
        services.AddSingleton(provider => new VoicePythonRuntime(Path.Combine(dataDirectory, "voice-runtime")));
        services.AddSingleton<IVoiceCenter>(provider => new VoiceCenter(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(VoiceCenter)),
            provider.GetRequiredService<Artas.Core.Configuration.IArtasConfigStore>(),
            provider.GetRequiredService<Artas.Core.Security.ISecureCredentialStore>(),
            dataDirectory,
            provider.GetRequiredService<VoicePythonRuntime>(),
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>()));
        services.AddSingleton<IVoiceSpeechBackendResolver>(provider => new VoiceSpeechBackendResolver(
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>(),
            provider.GetRequiredService<VoicePythonRuntime>(),
            provider.GetRequiredService<Artas.Core.Security.ISecureCredentialStore>(),
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(VoiceCenter))));
        services.AddSingleton<ITextToSpeechService>(provider =>
        {
            var settings = provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>();
            var rate = settings["tts_rate"]?.GetValue<int>() is { } configuredRate ? Math.Clamp(configuredRate, -10, 10) : 0;
            return new PlatformTextToSpeechService(
                settings["tts_enabled"]?.GetValue<bool>() is not false,
                rate,
                settings["tts_piper_path"]?.GetValue<string>(),
                settings["tts_piper_model"]?.GetValue<string>(),
                provider.GetRequiredService<IVoiceSpeechBackendResolver>());
        });
        services.AddSingleton<IClipboardService>(new DesktopClipboard(channel));
        services.AddSingleton<IToolAction, OpenUrlToolAction>();
        services.AddSingleton<IToolAction, SearchWebToolAction>();
        services.AddSingleton<IToolAction, FetchWebpageToolAction>();
        services.AddSingleton<IToolAction, ExtractWebpageContactsToolAction>();
        services.AddSingleton<IToolAction, SearchWebpageTextToolAction>();
        services.AddSingleton<IToolAction, SearchWebResultsToolAction>();
        services.AddSingleton(provider => new PresentationSources(dataDirectory, provider.GetRequiredService<Artas.Core.Security.ISecureCredentialStore>()));
        services.AddSingleton<IToolAction, CompileResearchReportToolAction>();
        services.AddSingleton<IToolAction, ComposeEmailToolAction>();
        services.AddSingleton<IPiperVoiceLibrary>(_ => new JsonPiperVoiceLibrary(Path.Combine(dataDirectory, "piper_voices.json")));
        services.AddSingleton<IMcpServerManager>(provider => new JsonMcpServerManager(Path.Combine(dataDirectory, "mcp_servers.json"), provider.GetRequiredService<Artas.Core.Security.ISecureCredentialStore>()));
        services.AddSingleton<IMcpToolCatalog>(provider => (IMcpToolCatalog)provider.GetRequiredService<IMcpServerManager>());
        services.AddSingleton<IToolAction>(provider => new McpCallToolAction(provider.GetRequiredService<IMcpServerManager>()));
        services.AddSingleton<IToolAction>(provider => new AnalyzeProjectToolAction(
            provider.GetRequiredService<Artas.AI.Contracts.ILocalReasoningProvider>(),
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>()["context_size"]?.GetValue<int>() ?? 8192,
            provider.GetRequiredService<RuntimeReasoningSettings>()));
        services.AddSingleton<IToolAction, OpenFolderToolAction>();
        services.AddSingleton<IToolAction, OpenFileToolAction>();
        services.AddSingleton<IToolAction, SearchFilesToolAction>();
        services.AddSingleton<IToolAction, SearchFoldersToolAction>();
        services.AddSingleton<IToolAction, SearchTextInFilesToolAction>();
        services.AddSingleton<IToolAction, FindLargeFilesToolAction>();
        services.AddSingleton<IToolAction, CompareFilesToolAction>();
        services.AddSingleton<WindowsWindowManager>();
        services.AddSingleton<Artas.Automation.Contracts.IWindowManager>(provider => provider.GetRequiredService<WindowsWindowManager>());
        services.AddSingleton<Artas.Automation.Contracts.IWindowController>(provider => provider.GetRequiredService<WindowsWindowManager>());
        services.AddSingleton<Artas.Automation.Contracts.IWindowStackingOrderProvider>(provider => provider.GetRequiredService<WindowsWindowManager>());
        services.AddSingleton<Artas.Automation.Contracts.IInputController, WindowsInputController>();
        services.AddSingleton<Artas.Automation.Contracts.IProcessController, WindowsProcessController>();
        services.AddSingleton<Artas.Automation.Contracts.IForegroundWindowTracker>(provider =>
        {
            var tracker = new PollingForegroundWindowTracker(provider.GetRequiredService<Artas.Automation.Contracts.IWindowManager>(), desktopPid);
            tracker.Start();
            return tracker;
        });
        services.AddSingleton<Artas.Automation.Contracts.IWindowElementInspector, Artas.Automation.Windows.WindowsUiaWindowElementInspector>();
        services.AddSingleton<Artas.Automation.Contracts.IWindowElementActionGateway, Artas.Automation.Windows.WindowsUiaWindowElementActionGateway>();
        services.AddSingleton<Artas.Automation.Contracts.ISemanticScreenContextProvider>(provider => new Artas.Automation.SemanticScreenContextProvider(
            provider.GetRequiredService<Artas.Automation.Contracts.IWindowController>(),
            provider.GetRequiredService<Artas.Automation.Contracts.IWindowElementInspector>(),
            provider.GetRequiredService<Artas.Automation.Contracts.IForegroundWindowTracker>(),
            provider.GetService<Artas.Automation.Contracts.IWindowStackingOrderProvider>(),
            desktopPid));
        services.AddSingleton<IToolAction, ListWindowsToolAction>();
        services.AddSingleton<IToolAction, DescribeScreenToolAction>();
        services.AddSingleton<IToolAction, WatchScreenToolAction>();
        services.AddSingleton<IToolAction, OperateScreenToolAction>();
        services.AddSingleton<Artas.Execution.LiveControlModeState>();
        services.AddSingleton<Artas.Execution.LastCreatedArtifactState>();
        services.AddSingleton<IToolAction, SetLiveModeToolAction>();
        services.AddSingleton<IToolAction, ListWindowElementsToolAction>();
        services.AddSingleton<IToolAction, ClickElementToolAction>();
        services.AddSingleton<IToolAction, FocusWindowToolAction>();
        services.AddSingleton<IToolAction, CloseWindowToolAction>();
        services.AddSingleton<IToolAction, MinimizeActiveWindowToolAction>();
        services.AddSingleton<IToolAction, MaximizeActiveWindowToolAction>();
        services.AddSingleton<IToolAction, RestoreActiveWindowToolAction>();
        services.AddSingleton<IToolAction, SnapActiveWindowToolAction>();
        services.AddSingleton(provider => new CoordinateInputVisualVerifier(provider.GetService<IScreenContextProvider>()));
        services.AddSingleton<IToolAction, TypeTextToolAction>();
        services.AddSingleton<IToolAction, PressKeysToolAction>();
        services.AddSingleton<IToolAction, MoveCursorToolAction>();
        services.AddSingleton<IToolAction, ClickCursorToolAction>();
        services.AddSingleton<IToolAction, ScrollCursorToolAction>();
        services.AddSingleton<IToolAction, DragCursorToolAction>();
        services.AddSingleton(provider => new ApplicationCatalog(
            Path.Combine(dataDirectory, "index", "apps.json"),
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>()));
        services.AddSingleton<IToolAction, LaunchAppToolAction>();
        services.AddSingleton<IToolAction, RescanApplicationsToolAction>();
        services.AddSingleton<IToolAction, GetTaskHistoryToolAction>();
        services.AddSingleton<IToolAction, RunShellCommandToolAction>();
        services.AddSingleton<IToolAction, GetDateTimeToolAction>();
        services.AddSingleton<IToolAction, WaitToolAction>();
        services.AddSingleton<IToolAction, GetSystemInfoToolAction>();
        services.AddSingleton<IToolAction, GetBatteryStatusToolAction>();
        services.AddSingleton<IToolAction, ListProcessesToolAction>();
        services.AddSingleton<IToolAction, TerminateProcessToolAction>();
        services.AddSingleton<IToolAction, NetworkStatusToolAction>();
        services.AddSingleton<IToolAction, PowerControlToolAction>();
        services.AddSingleton<IToolAction, EmptyRecycleBinToolAction>();
        services.AddSingleton<IToolAction, GetPathSizeToolAction>();
        services.AddSingleton<IToolAction, OverwriteFileToolAction>();
        services.AddSingleton<IToolAction, CloseAllWindowsToolAction>();
        services.AddSingleton<IToolAction, OpenLatestPresentationToolAction>();
        services.AddSingleton<IToolAction, OpenLatestScreenshotToolAction>();
        services.AddSingleton<IToolAction, GetVolumeToolAction>();
        services.AddSingleton<IToolAction, SetVolumeToolAction>();
        services.AddSingleton<IToolAction, ChangeVolumeToolAction>();
        services.AddSingleton<IToolAction, UnmuteVolumeToolAction>();
        services.AddSingleton<IToolAction, SpeakTextToolAction>();
        services.AddSingleton<IToolAction, GetClipboardToolAction>();
        services.AddSingleton<IToolAction, SetClipboardToolAction>();
        services.AddSingleton<IScreenContextProvider, WindowsScreenContextProvider>();
        services.AddSingleton<IToolAction>(serviceProvider => new TakeScreenshotToolAction(serviceProvider.GetRequiredService<IScreenContextProvider>()));
        services.AddSingleton<IToolAction, CreateFolderToolAction>();
        services.AddSingleton<IToolAction, CreateFileToolAction>();
        services.AddSingleton<IToolAction, ReadTextFileToolAction>();
        services.AddSingleton<IToolAction, ListDirectoryToolAction>();
        services.AddSingleton<IToolAction, AppendFileToolAction>();
        services.AddSingleton<IToolAction, ReplaceInFileToolAction>();
        services.AddSingleton<IToolAction, CopyPathToolAction>();
        services.AddSingleton<IToolAction, MovePathToolAction>();
        services.AddSingleton<IToolAction, DeletePathToolAction>();
        services.AddSingleton<IToolAction, BatchMovePathsToolAction>();
        services.AddSingleton<IToolAction, BatchCopyPathsToolAction>();
        services.AddSingleton<IToolAction, BatchDeletePathsToolAction>();
        services.AddSingleton<IToolAction, CreateArchiveToolAction>();
        services.AddSingleton<IToolAction, ExtractArchiveToolAction>();
        services.AddSingleton<IToolAction, CompareFoldersToolAction>();
        services.AddSingleton<IToolAction, AnalyzeTableToolAction>();
        services.AddSingleton<IToolAction, RestoreDocumentBackupToolAction>();
        services.AddSingleton<IToolAction, ConvertDocumentToolAction>();
        services.AddSingleton<IToolAction, ConvertFolderDocumentsToolAction>();
        services.AddSingleton<IToolAction>(provider => new SummarizeDocumentToolAction(
            provider.GetRequiredService<Artas.AI.Contracts.ILocalReasoningProvider>(),
            provider.GetRequiredService<System.Text.Json.Nodes.JsonObject>()["context_size"]?.GetValue<int>() ?? 8192,
            provider.GetRequiredService<RuntimeReasoningSettings>()));
        services.AddSingleton<IToolDispatcher, ToolDispatcher>();
        services.AddSingleton(provider => new DeterministicCommandOrchestrator(
            provider.GetRequiredService<IToolDispatcher>(),
            provider.GetRequiredService<Artas.Execution.LiveControlModeState>(),
            provider.GetRequiredService<Artas.Execution.LastCreatedArtifactState>()));
        services.AddSingleton<Artas.Core.Customization.ICustomCommandService>(provider => new Artas.Execution.Customization.CustomCommandService(
            Path.Combine(dataDirectory, "custom_commands.json"),
            provider.GetRequiredService<IToolDispatcher>()));
        var taskEventStore = new Artas.Infrastructure.Tasks.TaskEventStore(Path.Combine(dataDirectory, "task_events.jsonl"));
        services.AddSingleton(taskEventStore);
        services.AddSingleton<Artas.Core.Tasks.ITaskHistoryStore>(taskEventStore);
        services.AddSingleton<Artas.Core.Tasks.ITaskHistoryReader>(taskEventStore);
        services.AddSingleton<Artas.Core.Tasks.ICommandQueueStore>(new Artas.Infrastructure.Tasks.JsonCommandQueueStore(Path.Combine(dataDirectory, "command_queue.json")));
        services.AddSingleton<Artas.Core.Memory.ILocalMemoryStore>(new Artas.Infrastructure.Memory.JsonLocalMemoryStore(Path.Combine(dataDirectory, "memory.json")));
        services.AddSingleton<IArtasSkillLibrary>(new JsonArtasSkillLibrary(Path.Combine(dataDirectory, "skills.json")));
        services.AddSingleton<AutomaticMemoryState>();
        services.AddSingleton<IToolAction, RememberFactToolAction>();
        services.AddSingleton<IToolAction, RecallMemoryToolAction>();
        services.AddSingleton<IToolAction, ForgetFactToolAction>();
        services.AddSingleton<IToolAction, ClearMemoryToolAction>();
        services.AddSingleton<Artas.Execution.Orchestration.IAutonomousStateVerifier>(provider => new Artas.Execution.Orchestration.AutonomousStateVerifier(
            provider.GetRequiredService<Artas.Automation.Contracts.IWindowController>(),
            provider.GetRequiredService<Artas.Automation.Contracts.IWindowElementInspector>()));
        services.AddSingleton(provider => new Artas.Execution.Orchestration.AutonomousCommandOrchestrator(
            provider.GetRequiredService<IToolDispatcher>(),
            provider.GetRequiredService<IReasoningProvider>(),
            provider.GetRequiredService<Artas.Infrastructure.Tasks.TaskEventStore>(),
            provider.GetRequiredService<Artas.Core.Memory.ILocalMemoryStore>(),
            provider.GetRequiredService<Artas.Execution.Orchestration.IAutonomousStateVerifier>(),
            provider.GetRequiredService<Artas.Automation.Contracts.ISemanticScreenContextProvider>(),
            provider.GetRequiredService<AutomaticMemoryState>(),
            provider.GetService<IMcpToolCatalog>()));
        services.AddSingleton(provider => new MainWindowViewModel(
            provider.GetRequiredService<DeterministicCommandOrchestrator>(),
            provider.GetService<IReasoningProvider>(),
            provider.GetService<Artas.Core.Configuration.ArtasConfigLoadResult>(),
            provider.GetRequiredService<Artas.Execution.Orchestration.AutonomousCommandOrchestrator>(),
            provider.GetRequiredService<SessionDeepSeekCredentialProvider>(),
            provider.GetRequiredService<PinnedModelDownloadService>(),
            provider.GetRequiredService<Artas.Core.Memory.ILocalMemoryStore>(),
            provider.GetRequiredService<ArtasConfigStore>(),
            provider.GetRequiredService<Artas.Presentation.Services.IAppearanceSettingsController>(),
            provider.GetRequiredService<Artas.Presentation.Services.IGlobalHotkeyService>(),
            provider.GetRequiredService<Artas.Core.Audio.ISoundCuePlayer>(),
            provider.GetRequiredService<PrivacyGateway>(),
            provider.GetRequiredService<RuntimeModelSettings>(),
            provider.GetRequiredService<HardwareSnapshot>(),
            provider.GetRequiredService<RuntimeReasoningSettings>(),
            provider.GetRequiredService<Artas.Core.Privacy.IPrivacyAuditEventReader>(),
            provider.GetRequiredService<Artas.Core.Tasks.ITaskHistoryStore>(),
            provider.GetRequiredService<Artas.Core.Workspace.IWorkspaceService>(),
            provider.GetRequiredService<OperatorRouteStateStore>(),
            provider.GetRequiredService<Artas.Core.Tasks.ICommandQueueStore>(),
            provider.GetRequiredService<AutomaticMemoryState>(),
            provider.GetRequiredService<Artas.Core.Customization.ICustomCommandService>(),
            provider.GetRequiredService<ITextToSpeechService>(),
            provider.GetRequiredService<IVoiceInputService>(),
            provider.GetRequiredService<ISpeechRecognitionModelStore>(),
            provider.GetRequiredService<ISpeechRecognitionModelSelection>(),
            provider.GetRequiredService<IPiperVoiceLibrary>(),
            provider.GetRequiredService<Artas.Execution.LiveControlModeState>()));
        _services = services.BuildServiceProvider();
        if (configLoad.Settings["sound_cues_enabled"]?.GetValue<bool>() is not false)
        {
            _ = _services!.GetRequiredService<Artas.Core.Audio.ISoundCuePlayer>().WarmAsync();
        }

        if (configLoad.Settings["runtime_auto_download"]?.GetValue<bool>() is not false)
        {
            var models = _services.GetRequiredService<DesktopModels>();
            var installer = _services.GetRequiredService<LlamaRuntimeInstaller>();
            var bin = configLoad.Settings["llama_bin_dir"]?.GetValue<string>() ?? "";
            _preparation = new DesktopPreparation(_services.GetRequiredService<ISpeechRecognitionModelStore>(),
                models, () => models.PrepareRuntimeAsync(installer, bin));
            _preparation.Start();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _services!.GetRequiredService<Artas.Execution.Applications.ApplicationCatalog>().RescanAsync(
                    _services!.GetRequiredService<IDesktopLauncher>(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
            }
        });
    }

    public DesktopSession Connect()
    {
            _ = _services!.GetRequiredService<Artas.Automation.Contracts.IForegroundWindowTracker>();
            var viewModel = _services!.GetRequiredService<MainWindowViewModel>();
            var sharedPrivacyGateway = _services!.GetRequiredService<PrivacyGateway>();
            // Privacy rules in the simplified settings govern automatic API use. A deliberate
            // manual provider choice is a separate explicit boundary and is not blocked by that auto toggle.
            var manualGateway = new PrivacyGateway("hybrid", 48000, new PrivacyCustomRules(true,false,true,true,true),
                _services!.GetRequiredService<IPrivacyAuditSink>());
            var window = new DesktopContext(channel)
            {
                ChatDirectory = Path.Combine(ArtasConfigStore.UserDataDirectory(),"desktop-chats"),
                ExplicitGateway = manualGateway,
                ManualApi = new DeepSeekReasoningProvider(_services!.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(DeepSeekReasoningProvider)),
                    manualGateway,_services!.GetRequiredService<ProviderUsageTracker>(),_services!.GetRequiredService<IDeepSeekCredentialProvider>(),
                    _services!.GetRequiredService<System.Text.Json.Nodes.JsonObject>(),_services!.GetRequiredService<RuntimeReasoningSettings>()),
                ApiProbe = _services!.GetRequiredService<DeepSeekReasoningProvider>(),
                Models = _services!.GetRequiredService<DesktopModels>(),
                Preparation = _preparation,
                ChatProvider = _services!.GetRequiredService<IReasoningProvider>(),
                Gateway = sharedPrivacyGateway,
                Sources = _services!.GetRequiredService<PresentationSources>(),
                Workspace = _services!.GetRequiredService<Artas.Core.Workspace.IWorkspaceService>(),
                TerminalSessions = _services!.GetRequiredService<ITerminalSessionService>(),
                ProjectChat = _services!.GetRequiredService<IProjectChatService>(),
                McpServers = _services!.GetRequiredService<Artas.Integrations.Contracts.IMcpServerManager>(),
                LocalModels = _services!.GetRequiredService<ILocalModelManager>(),
                ApiProviders = _services!.GetRequiredService<ApiProviderCatalog>(),
                ProviderUsageTracker = _services!.GetRequiredService<ProviderUsageTracker>(),
                ProviderSettings = _services!.GetRequiredService<System.Text.Json.Nodes.JsonObject>(),
                VoiceCenter = _services!.GetRequiredService<IVoiceCenter>(),
                Skills = _services!.GetRequiredService<IArtasSkillLibrary>(),
                Applications = _services!.GetRequiredService<Artas.Execution.Applications.ApplicationCatalog>(),
                DesktopLauncher = _services!.GetRequiredService<IDesktopLauncher>(),
            };
            var visibility = _services!.GetRequiredService<ApplicationVisibilityState>();
            var session = new DesktopSession(channel, viewModel, window, visibility);
            viewModel.TogglePaletteRequested += (_, _) => channel.Notify("toggle");
            viewModel.CompanionToggleRequested += (_, _) => channel.Notify("toggle");
            viewModel.ShowPaletteRequested += (_, _) => channel.Notify("show");
            viewModel.ApplicationExitRequested += (_, _) => channel.Notify("exit");
            var activationServer = _services!.GetRequiredService<InstanceActivationServer>();
            activationServer.ActivationRequested += (_, _) => channel.Notify("show");
            activationServer.Start();

            var hotkeyService = _services!.GetRequiredService<Artas.Presentation.Services.IGlobalHotkeyService>();
            hotkeyService.ToggleWindowRequested += (_, _) => channel.Notify("toggle");
            hotkeyService.PushToTalkStarted += (_, _) => channel.Post(_ => _ = viewModel.BeginPushToTalkAsync(), null);
            hotkeyService.PushToTalkEnded += (_, _) => channel.Post(_ => _ = viewModel.EndPushToTalkAsync(), null);
            if (hotkeyService is SharpHookGlobalHotkeyService keyboard)
            {
                var live = _services!.GetRequiredService<Artas.Execution.LiveControlModeState>();
                keyboard.ExitLive = () =>
                {
                    if (!live.IsEnabled) return false;
                    live.Disable();
                    return true;
                };
            }
            hotkeyService.Start();

            return session;
    }

    public void Dispose() => _services?.Dispose();
}
