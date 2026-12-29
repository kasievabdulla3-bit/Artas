using Artas.Execution.Orchestration;
using System.Text.Json;
using System.Windows.Input;
using Artas.Core.Audio;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Execution.Contracts;
using Artas.Execution.ProjectChat;
using Artas.Integrations.Contracts;
using Artas.Presentation.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace Artas.Engine;

// A narrow desktop API. No reflection, arbitrary process execution, or keys in view snapshots.
internal sealed class DesktopBridge(DesktopContext host, MainWindowViewModel vm, DesktopProject project, ITerminalSessionService terminalSessions, IProjectChatService projectChat, IMcpServerManager mcpServers, IVoiceCenter? voiceCenter = null, ILocalModelManager? localModels = null, Artas.AI.Providers.ApiProviderCatalog? apiProviders = null)
{
    private readonly DesktopTerminalBridge terminal = new(terminalSessions);
    private readonly DesktopModelBridge models = new(localModels);
    private readonly DesktopApiProviderBridge apiProviderBridge = new(apiProviders, host.ApiProbe);
    private CancellationTokenSource? projectChatCancellation;
    private readonly DesktopDirectories foldersIndex=new(host.ChatDirectory);
    private readonly DesktopChats chats = new(host,vm);
    private readonly DesktopSkillBridge skills = new(host.Skills);
    private bool fileOperation;
    private bool applicationIndexScanning;
    private string? consoleConfirmation;
    public bool PickerActive { get; private set; }

    private async Task<T> PickAsync<T>(Func<Task<T>> picker)
    {
        PickerActive = true;
        try { return await picker().ConfigureAwait(true); }
        finally { PickerActive = false; }
    }

    private readonly ChatAttachmentEditor attachmentEditor = new();
    private readonly Dictionary<string,List<string>> chatFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string,string[]> chatImages = new(StringComparer.Ordinal);
    internal string[] CurrentImages() => chatImages.GetValueOrDefault(chats.Current) ?? [];
    internal string[] CurrentFiles() => chatFiles.TryGetValue(chats.Current, out var files) ? [..files] : [];
    private object[] Attached() => CurrentFiles().Select((path,index) => (object)new { index, name = Path.GetFileName(path), editable = ChatAttachmentEditor.Supports(path) }).ToArray();

    internal string ChatScope => chats.Current;
    internal async Task<string?> PickOutputFolderAsync()
    {
        var before = chats.Current;
        var selection = await PickAsync(() => host.PickAsync("Выберите разрешённую папку для этой команды", folder: true));
        if (before != chats.Current || selection.Count != 1) return null;
        return selection[0];
    }

    internal string[] OperatorFolders() => foldersIndex.Snapshot();

    private async Task<string> ProjectRequestAsync(ICommand command)
    {
        vm.IsProjectCommand = true;
        try { return await ConsoleRequestAsync(command).ConfigureAwait(true); }
        finally { vm.IsProjectCommand = false; }
    }

    private string selectedEndpoint = "";
    internal string Endpoint => vm.IsApiOnlyEnabled ? "deepseek" : selectedEndpoint;
    internal int Effort => vm.InputEffort ?? (vm.LocalThinkingEnabledDraft ? 2 : 0);

    internal async Task SelectChoiceAsync(int effort, string? provider = null, string? path = null)
    {
        if (provider is not null)
        {
            if (path is not null && provider.Length == 0)
            {
                if (vm.IsApiOnlyEnabled)
                    throw new InvalidOperationException("Сначала отключите режим «Только API» в настройках.");
                if ((vm.SelectedModelSelectionMode.Value == "manual" ? vm.ModelPathDraft : "") != path)
                    await DesktopModelBridge.SelectAsync(vm, path.Length > 0 ? "manual" : "auto",
                        path, vm.FastModelPathDraft, vm.FastModelEnabled);
            }
            selectedEndpoint = provider;
        }
        vm.InputEffort = Math.Clamp(effort, 0, 3);
        host.Invalidate();
    }

    internal bool ChatBusy => chats.Responding;
    internal object IslandChoices() => new { providers = chats.Providers, models = host.Models?.Snapshot(), endpoint = Endpoint, effort = Effort, apiOnly = vm.IsApiOnlyEnabled,
        deep = vm.DeepSeekEnabledDraft ? vm.SelectedDeepSeekModel.Value : null,
        local = vm.SelectedModelSelectionMode.Value == "manual" ? vm.ModelPathDraft : "" };
    public void Checkpoint()=>chats.Checkpoint();
    public object State(long revision) => new
    {
        recent = vm.RecentName, endpoint = Endpoint, effort = Effort, vm.ToggleHotkey,vm.Dictation,chatId=chats.Current, attached=Attached(), imageCount=CurrentImages().Length, responding=chats.Responding, providers=chats.Providers, rules=host.Gateway?.CustomRules,
        revision, vm.StatusText, vm.OperatorStateText, vm.IsBusy, vm.IsAutonomousPaused, liveUntil = vm.LiveUntil?.ToUnixTimeMilliseconds(),
        vm.IsAutonomousExecutionActive, vm.IsConfirmationRequired, vm.ConfirmationText,
        confirmation = vm.OperatorConfirmationCard, vm.TrustedRootPath, vm.TrustedRootStatus,
        canStop = vm.StopCommand.CanExecute(null), canPause = vm.PauseAutonomousCommand.CanExecute(null),
        canResume = vm.ResumeAutonomousCommand.CanExecute(null), canConfirm = vm.ConfirmCommand.CanExecute(null),
        vm.Transcript, vm.AppliedPrivacyModeLabel, privacy = vm.SelectedPrivacyMode.Value,
        vm.PrivacyModeOptions, vm.PrivacyModeDescription, vm.IsMemoryIncognitoEnabled, vm.IsApiOnlyEnabled,
        vm.LocalThinkingEnabledDraft, vm.DeepSeekEnabledDraft, vm.DeepSeekModelOptions,
        deepSeek = vm.SelectedDeepSeekModel.Value, vm.ModelRoutingDescription, vm.CredentialStatus,
        vm.ModelPathDraft, vm.FastModelPathDraft, vm.FastModelEnabled, vm.ModelSelectionModeOptions,
        routing = vm.SelectedModelSelectionMode.Value,
        vm.IsRestoredQueueAwaitingResume, queue = vm.QueuedCommands.Select(x => x.CommandPreview).ToArray(),
        plan = vm.OperatorPlanCard, vm.AuditStatus, history = vm.TaskAuditRuns.ToArray(),
        audit = vm.PrivacyAuditEvents.ToArray(), vm.CanShowMorePrivacyAuditEvents, vm.CanShowMoreTaskAuditRuns,
        facts = vm.MemoryFacts.Select(x => new { x.Key, x.Value }).ToArray(), vm.MemoryStatus,
        vm.CanShowMoreMemoryFacts, vm.CompanionEnabled, vm.CompanionMotionEnabled, vm.SoundCuesEnabled,
        vm.HideOnBlur, vm.HotkeyStatus, vm.PushToTalkHotkeyText, vm.IsVoiceInputEnabled, vm.IsVoiceAutoStopEnabled,
        vm.IsVoiceReadySoundEnabled, vm.VoiceInputStateText, vm.VoiceInputButtonText, vm.VoiceInputBackendCapability,
        phase = vm.VoiceInputPhase.ToString(), vm.VoiceInputLevel, vm.SelectedVoiceInputDeviceName,
        devices = vm.VoiceInputDevices.Where(x => !x.IsMonitor).Select(x => x.Name).ToArray(),
        vm.SelectedSpeechModelKey, vm.EffectiveSpeechModelKey, vm.SpeechModelDownload, vm.VoiceModelPreparationText,
        vm.IsTextResponseSpeechEnabled, vm.IsSpeechOutputEnabled, vm.SpeechRate, vm.HasSpeechActivity,
        vm.HasPiperVoiceLibrary, voices = vm.PiperVoiceProfiles.Select(x => new { x.Id, x.DisplayName }).ToArray(),
        vm.HasCustomCommandEditorBackend, vm.IsCompanionActivityError, vm.IsCompanionActivitySuccess,
        vm.CompanionActivityTitle, vm.CompanionActivityDetail, vm.CompanionActivityProgressText,
        vm.IsCompanionActivityVisible, vm.SelectedDensity, vm.DensityOptions,
        applicationIndexScanning,
        applicationIndexCount = host.Applications?.Entries.Count ?? 0,
        applicationIndexStatus = ApplicationIndexStatus()
    };

    private string ApplicationIndexStatus()
    {
        if (applicationIndexScanning) return "Индекс обновляется…";
        if (host.Applications is null || host.DesktopLauncher is null) return "Индексация программ недоступна";
        var count = host.Applications.Entries.Count;
        return count == 0 ? "Индекс пока пуст" : "В индексе " + count + " программ";
    }

    private static async Task ExecuteAsync(ICommand command)
    {
        if (!command.CanExecute(null)) throw new InvalidOperationException("Сейчас действие недоступно.");
        if (command is IAsyncRelayCommand asyncCommand) await asyncCommand.ExecuteAsync(null).ConfigureAwait(true);
        else command.Execute(null);
    }

    private static VoiceProviderKind ParseVoiceProvider(string value) => value.Trim().ToLowerInvariant() switch
    {
        "piper" => VoiceProviderKind.Piper,
        "kokoro" => VoiceProviderKind.Kokoro,
        "qwen3" or "qwen" => VoiceProviderKind.Qwen3,
        "elevenlabs" => VoiceProviderKind.ElevenLabs,
        "fishaudio" or "fish" => VoiceProviderKind.FishAudio,
        _ => VoiceProviderKind.System,
    };

    // A console request may span a confirmation. Never replay earlier chat messages
    // or the output of the next queued request in the console.
    internal static string ConsoleResult(string before, string after, string status)
    {
        if (!after.StartsWith(before, StringComparison.Ordinal)) return status;
        var appended = after[before.Length..].Trim();
        if (appended.StartsWith("> ", StringComparison.Ordinal))
        {
            var split = appended.IndexOf("\n\n", StringComparison.Ordinal);
            if (split < 0) return status;
            appended = appended[(split + 2)..];
        }
        var next = appended.IndexOf("\n\n> ", StringComparison.Ordinal);
        if (next >= 0) appended = appended[..next];
        return appended.Length == 0 ? status : appended;
    }


    internal static bool ShouldUseOperator(string text, string context, string provider, string skills) =>
        context.Length == 0
        && skills.Length == 0
        && (AssistantDialogue.WantsHelp(text) || AssistantDialogue.MissingArgument(text) is not null
            || DeterministicCommandOrchestrator.SearchIndex(text) != 0
            || Artas.Execution.Orchestration.DeterministicCommandOrchestrator.IsOpenLastCreatedArtifactCommand(text) || DeterministicRouter.Match(text) is { Count: > 0 } || ObjectiveShape.IsComplexObjective(text) || ObjectiveShape.IsActionableObjective(text));

    private async Task<string> ConsoleRequestAsync(ICommand command)
    {
        var before = vm.Transcript;
        consoleConfirmation = null;
        await ExecuteAsync(command).ConfigureAwait(true);
        if (vm.IsConfirmationRequired) consoleConfirmation = vm.ConfirmationText;
        return ConsoleResult(before, vm.Transcript, vm.StatusText);
    }

    public async Task<object?> RunAsync(string? action, JsonElement data, long revision)
    {
        string Text(string key = "value") => data.GetProperty(key).GetString() ?? string.Empty;
        string? OptionalText(string key) => data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        bool Flag() => data.GetProperty("value").GetBoolean();
        int Int(string key, int fallback) => data.TryGetProperty(key, out var number) && number.TryGetInt32(out var integer) ? integer : fallback;
        long Long(string key, long fallback) => data.TryGetProperty(key, out var number) && number.TryGetInt64(out var integer) ? integer : fallback;
        string RequireTrustedProjectRoot()
        {
            var root = vm.TrustedRootPath;
            if (root.Length == 0 || root != Text("root")) throw new InvalidOperationException("Выберите проект заново перед действием с проектом.");
            return root;
        }
        ProjectChatAttachment[] ChatAttachments()
        {
            if (!data.TryGetProperty("attachments", out var array))
            {
                return [];
            }

            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 3)
            {
                throw new InvalidOperationException("Project chat принимает максимум 3 attachments.");
            }

            var attachments = new List<ProjectChatAttachment>(array.GetArrayLength());
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() > 3
                    || !item.TryGetProperty("path", out var pathElement) || pathElement.ValueKind != JsonValueKind.String
                    || item.EnumerateObject().Any(property => property.Name is not ("path" or "start" or "end")))
                {
                    throw new InvalidOperationException("Некорректный file attachment project chat.");
                }

                var hasStart = item.TryGetProperty("start", out var startElement);
                var hasEnd = item.TryGetProperty("end", out var endElement);
                if (hasStart && (startElement.ValueKind != JsonValueKind.Number || !startElement.TryGetInt32(out _))
                    || hasEnd && (endElement.ValueKind != JsonValueKind.Number || !endElement.TryGetInt32(out _)))
                {
                    throw new InvalidOperationException("Selection offsets project chat должны быть integer character offsets.");
                }

                int? start = hasStart && startElement.TryGetInt32(out var startValue) ? startValue : null;
                int? end = hasEnd && endElement.TryGetInt32(out var endValue) ? endValue : null;
                attachments.Add(new ProjectChatAttachment(pathElement.GetString() ?? string.Empty, start, end));
            }

            return attachments.ToArray();
        }
        switch (action)
        {
            case "init": vm.RefreshAuditCommand.Execute(null); return vm.CommandSuggestions;
            case "choices": return IslandChoices();
            case "choice":
                await SelectChoiceAsync(Int("effort", Effort), OptionalText("provider"), OptionalText("path"));
                break;
            case "recent":
                if (vm.RecentName is null || vm.IsBusy || vm.IsConfirmationRequired || chats.Responding)
                    throw new InvalidOperationException("Нет доступного результата.");
                vm.DraftCommand = "открой его";
                await ExecuteAsync(vm.SubmitCommand);
                break;
            case "island.submit":
                if (vm.IsBusy || vm.IsConfirmationRequired || chats.Responding ||
                    Text().Trim().Length is 0 or > 2000 || Text("provider") != Endpoint ||
                    Endpoint.Length == 0 && Text("path") != (vm.SelectedModelSelectionMode.Value == "manual" ? vm.ModelPathDraft : ""))
                    throw new InvalidOperationException("Обновите выбор модели или дождитесь завершения команды.");
                return await RunAsync(Endpoint.Length > 0 ? "chat.answer" : "submit", data, revision);
            case "window.hotkey":
                vm.HotkeyDraftText=Text();
                await ExecuteAsync(vm.SaveHotkeyCommand);
                return string.Equals(vm.ToggleHotkey,Text(),StringComparison.OrdinalIgnoreCase);
            case "dictation.ack": vm.ClearDictation(Int("id",0)); break;
            case "dictate":
                if(vm.VoiceInputPhase != Artas.Core.Audio.VoiceInputPhase.Recording)vm.DictationTarget=Text()=="project"?"project":"main";
                try{await ExecuteAsync(vm.ToggleVoiceInputCommand);}
                finally{if(vm.VoiceInputPhase!=Artas.Core.Audio.VoiceInputPhase.Recording)vm.DictationTarget="";}
                break;
            case "private.start":
            case "private.end":
                vm.ClearDictation();
                chats.ResetPrivate();
                if(vm.IsMemoryIncognitoEnabled!=(action=="private.start"))vm.ToggleMemoryIncognitoCommand.Execute(null);
                if(vm.IsMemoryIncognitoEnabled!=(action=="private.start"))throw new InvalidOperationException("Режим недоступен.");
                break;
            case "directories.list":
                if (foldersIndex.LoadError) throw new InvalidOperationException("Не удалось прочитать список разрешений.");
                return foldersIndex.List();
            case "directories.open":
                var openDir = foldersIndex.Resolve(Text());
                if (host.DesktopLauncher is not { CanOpenPaths:true } dirLauncher || !Directory.Exists(openDir))
                    throw new InvalidOperationException("Папка недоступна.");
                dirLauncher.OpenPath(openDir);
                return true;
            case "directories.add":
            case "directories.remove":
            case "directories.allow":
                if (vm.IsBusy || vm.IsConfirmationRequired || vm.IsAutonomousPaused || vm.QueuedCommands.Count > 0)
                    throw new InvalidOperationException("Завершите текущие команды перед изменением разрешений.");
                if (action == "directories.add")
                {
                    var extra = await PickAsync(() => host.PickAsync("Разрешить Artas работать в папках", folder: true, multiple: true));
                    foreach (var dir in extra)
                        if (dir is { } path) foldersIndex.Set(path,true);
                }
                else foldersIndex.Set(foldersIndex.Resolve(Text()), action == "directories.allow");
                return foldersIndex.List();
            case "apps.rescan":
                if (applicationIndexScanning) throw new InvalidOperationException("Индекс уже обновляется.");
                if (host.Applications is null || host.DesktopLauncher is null) throw new InvalidOperationException("Индексация программ недоступна.");
                applicationIndexScanning = true;
                try
                {
                    var scan = await host.Applications.RescanAsync(host.DesktopLauncher, CancellationToken.None).ConfigureAwait(true);
                    if (!scan.Success && scan.Count == 0) throw new InvalidOperationException(scan.Error ?? "Не удалось обновить индекс программ.");
                    return new
                    {
                        scan.Success,
                        scan.Count,
                        scan.ScannedFiles,
                        scan.Error,
                        message = scan.Error is null
                            ? "Индекс обновлён: " + scan.Count + " программ."
                            : "Индекс частично обновлён: " + scan.Count + " программ."
                    };
                }
                finally { applicationIndexScanning = false; }
            case "chat.attach":
                if (vm.IsBusy || chats.Responding || vm.IsConfirmationRequired || vm.IsAutonomousPaused || vm.QueuedCommands.Count > 0)
                    throw new InvalidOperationException("Завершите текущую команду.");
                var chatId = chats.Current;
                var attachments = await PickAsync(() => host.PickAsync("Добавить в контекст этого чата", multiple: true));
                if (chatId != chats.Current || attachments.Count == 0) return Attached();
                var paths = attachments;
                var selected = CurrentFiles().Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (selected.Count > 8) throw new InvalidOperationException("В чате можно использовать до восьми файлов.");
                await Task.Run(() => Artas.Execution.Tools.ChatFileReader.Read(selected,CancellationToken.None));
                if (chatId == chats.Current) chatFiles[chatId] = selected;
                return Attached();
            case "chat.edit":
            case "chat.save":
                if (fileOperation || vm.IsBusy || chats.Responding || vm.IsConfirmationRequired || vm.IsAutonomousPaused ||
                    vm.QueuedCommands.Count > 0 || Text("chat") != chats.Current)
                    throw new InvalidOperationException("Вернитесь в чат с этим вложением и завершите текущую команду.");
                fileOperation = true;
                try
                {
                    if (action == "chat.edit")
                    {
                        var attachment = CurrentFiles().ElementAtOrDefault(Int("index",-1))
                            ?? throw new InvalidOperationException("Вложение недоступно.");
                        return await attachmentEditor.ReadAsync(chats.Current, attachment);
                    }
                    await attachmentEditor.SaveAsync(chats.Current, CurrentFiles(), Text("editId"), Text());
                    return Attached();
                }
                finally { fileOperation = false; }
            case "chat.detach":
                if (vm.IsBusy || chats.Responding || vm.IsConfirmationRequired || vm.IsAutonomousPaused || vm.QueuedCommands.Count > 0
                    || Text("chat") != chats.Current || !chatFiles.TryGetValue(chats.Current,out var activeFiles))
                    throw new InvalidOperationException("Сначала завершите текущую команду.");
                attachmentEditor.Clear();
                activeFiles.RemoveAt(Int("index",-1));
                return Attached();
            case "chats": return chats.List();
            case "chat.select": chats.Select(Text(),false);attachmentEditor.Clear();break;
            case "chat.delete": chats.Select(Text(),true);attachmentEditor.Clear();chatFiles.Remove(Text());chatImages.Remove(Text());break;
            case "chat.answer":
                if(data.TryGetProperty("fresh",out var freshChat)&&freshChat.GetBoolean())chats.Select("",false);
                vm.InputEffort=Math.Clamp(Int("effort",0),0,3);
                var answerText = Text();
                var answerProvider = Text("provider");
                var answerContext = Text("context");
                var answerSkills = OptionalText("skills") ?? string.Empty;
                if (ShouldUseOperator(answerText, answerContext, answerProvider, answerSkills) || (vm.WaitingForDetail && answerContext.Length == 0 && answerSkills.Length == 0))
                {
                    vm.DraftCommand = answerText;
                    await ExecuteAsync(vm.SubmitCommand).ConfigureAwait(true);
                }
                else
                {
                    await chats.SendAsync(answerText, answerContext, answerProvider, answerSkills, CurrentFiles());
                }
                break;
            case "chat.stop": chats.Stop();break;
            case "provider.add": await chats.AddProviderAsync(Text("url"),Text("model"),Text());break;
            case "provider.remove": await chats.RemoveProviderAsync(Text()); if (selectedEndpoint == Text()) selectedEndpoint = ""; break;
            case "auto.rules":
                await vm.SetAutoRulesAsync(new Artas.Core.Privacy.PrivacyCustomRules(
                    data.GetProperty("cloud").GetBoolean(),data.GetProperty("block").GetBoolean(),
                    data.GetProperty("redact").GetBoolean(),data.GetProperty("files").GetBoolean(),
                    data.GetProperty("memory").GetBoolean()));
                break;
            case "skills.capability": return skills.Capability();
            case "skills.list": return await skills.ListAsync();
            case "skills.import": return await skills.ImportAsync(data);
            case "skills.update": return await skills.UpdateAsync(data);
            case "skills.enable": return await skills.SetEnabledAsync(data);
            case "skills.delete": return await skills.RemoveAsync(data);
            case "setup.status":
            case "setup.retry":
                return host.Preparation?.Status(action == "setup.retry") ?? new { enabled = false };
            case "models.list": return await host.Models!.ListAsync();
            case "models.scan": return await host.Models!.ListAsync(true);
            case "models.status": return host.Models!.Snapshot();
            case "models.download": return host.Models!.Download(Text());
            case "models.cancel": host.Models!.Cancel(Text()=="scan");return host.Models.Snapshot();
            case "models.pick":
                var weights=await PickAsync(()=>host.PickAsync("Добавить GGUF", filter: "GGUF (*.gguf)"));
                return weights.Count>0 && weights[0] is { } file && file.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)
                    ? await host.Models!.ListAsync(folder:Path.GetDirectoryName(file)) : host.Models!.Snapshot();
            case "project.console":
                if (vm.IsBusy || vm.IsConfirmationRequired || vm.IsAutonomousPaused || vm.QueuedCommands.Count > 0)
                    throw new InvalidOperationException("Сначала завершите текущую команду.");
                if (vm.TrustedRootPath != Text("root"))
                    throw new InvalidOperationException("Папка проекта изменилась. Обновите дерево.");
                if (string.IsNullOrWhiteSpace(Text())) throw new InvalidOperationException("Введите команду.");
                vm.DraftCommand = Text("mode") switch
                {
                    "op" when !vm.IsApiOnlyEnabled => Text(),
                    "shell" when !vm.IsApiOnlyEnabled && !string.IsNullOrWhiteSpace(vm.TrustedRootPath) =>
                        ProjectActions.Command("shell", "", Text()),
                    _ => throw new InvalidOperationException("Проверьте папку и режим оператора.")
                };
                return await ProjectRequestAsync(vm.SubmitCommand).ConfigureAwait(true);
            case "project.action":
                if (vm.IsBusy || vm.IsApiOnlyEnabled || vm.IsConfirmationRequired || vm.IsAutonomousPaused ||
                    string.IsNullOrWhiteSpace(vm.TrustedRootPath) || vm.TrustedRootPath != Text("root"))
                    throw new InvalidOperationException("Проверьте папку, режим API и текущую задачу.");
                vm.DraftCommand = ProjectActions.Command(Text("operation"), Text("path"), Text());
                await ProjectRequestAsync(vm.SubmitCommand).ConfigureAwait(true);
                break;
            case "submit":
                vm.InputEffort=Math.Clamp(Int("effort",0),0,3);
                if(chats.Responding)throw new InvalidOperationException("Дождитесь ответа или остановите его.");
                if (Text().Trim().Length == 0) break;
                if(data.TryGetProperty("fresh",out var fresh)&&fresh.GetBoolean())chats.Select("",false);
                if (CurrentFiles().Length > 0 && !vm.WaitingForDetail && !ShouldUseOperator(Text(),"","","") && !vm.LiveUntil.HasValue)
                {
                    await chats.SendAsync(Text(),"","","",CurrentFiles());
                    break;
                }
                vm.DraftCommand = Text();
                await ExecuteAsync(vm.SubmitCommand).ConfigureAwait(true);
                break;
            case "cancel":
            case "approve":
                if (revision != data.GetProperty("revision").GetInt64() || !vm.IsConfirmationRequired)
                    throw new InvalidOperationException("Запрос изменился. Проверьте его ещё раз.");
                ICommand decision = action == "approve" ? vm.ConfirmCommand : vm.CancelConfirmationCommand;
                if (consoleConfirmation is not null && ReferenceEquals(consoleConfirmation, vm.ConfirmationText))
                    return await ProjectRequestAsync(decision).ConfigureAwait(true);
                consoleConfirmation = null;
                await ExecuteAsync(decision).ConfigureAwait(true);
                break;
            case "stop": await ExecuteAsync(vm.StopCommand).ConfigureAwait(true); break;
            case "live.exit": vm.ExitLiveMode(); break;
            case "pause": await ExecuteAsync(vm.PauseAutonomousCommand).ConfigureAwait(true); break;
            case "resume": await ExecuteAsync(vm.ResumeAutonomousCommand).ConfigureAwait(true); break;
            case "queue.resume": await ExecuteAsync(vm.ResumeRestoredQueueCommand).ConfigureAwait(true); break;
            case "queue.remove":
                var queued = vm.QueuedCommands[data.GetProperty("index").GetInt32()];
                if (queued.CommandPreview == Text()) queued.CancelCommand.Execute(null);
                break;
            case "audit": vm.RefreshAuditCommand.Execute(null); break;
            case "history.more": vm.ShowMoreTaskAuditRunsCommand.Execute(null); break;
            case "audit.more": vm.ShowMorePrivacyAuditEventsCommand.Execute(null); break;
            case "history.clear": await ExecuteAsync(vm.RequestClearTaskHistoryCommand).ConfigureAwait(true); break;
            case "memory": vm.RefreshMemoryCommand.Execute(null); break;
            case "memory.more": vm.ShowMoreMemoryFactsCommand.Execute(null); break;
            case "memory.clear": await ExecuteAsync(vm.RequestClearMemoryCommand).ConfigureAwait(true); break;
            case "memory.delete":
            case "memory.edit":
                var fact = vm.MemoryFacts.Single(f => f.Key == Text("key") && f.Value == Text("old"));
                if (action == "memory.edit") fact.DraftValue = Text();
                await ExecuteAsync(action == "memory.edit" ? fact.SaveCommand : fact.DeleteCommand).ConfigureAwait(true);
                break;
            case "incognito": chats.ResetPrivate(); vm.ToggleMemoryIncognitoCommand.Execute(null); break;
            case "privacy":
                vm.SelectedPrivacyMode = vm.PrivacyModeOptions.Single(x => x.Value == Text());
                await ExecuteAsync(vm.ApplyPrivacyModeCommand).ConfigureAwait(true); break;
            case "thinking": await ExecuteAsync(vm.ToggleThinkingCommand).ConfigureAwait(true); break;
            case "apiOnly": vm.ToggleApiOnlyCommand.Execute(null); selectedEndpoint = ""; break;
            case "reasoning":
                vm.SelectedDeepSeekModel = vm.DeepSeekModelOptions.Single(x => x.Value == Text());
                vm.DeepSeekEnabledDraft = data.GetProperty("enabled").GetBoolean();
                await ExecuteAsync(vm.ApplyReasoningSettingsCommand).ConfigureAwait(true); break;
            case "routing":
                return await DesktopModelBridge.SelectAsync(vm, Text(), Text("path"), Text("fast"), data.GetProperty("enabled").GetBoolean()).ConfigureAwait(true);
            case "key":
                vm.ApiKeyDraft = Text();
                try { await ExecuteAsync(data.GetProperty("persist").GetBoolean() ? vm.SavePersistentApiKeyCommand : vm.SaveApiKeyCommand).ConfigureAwait(true); }
                finally { vm.ApiKeyDraft = string.Empty; }
                break;
            case "key.clear": await ExecuteAsync(vm.ClearApiKeyCommand).ConfigureAwait(true); break;
            case "mic": await ExecuteAsync(vm.ToggleVoiceInputCommand).ConfigureAwait(true); break;
            case "voice.refresh":
                await vm.RefreshVoiceInputDevicesAsync().ConfigureAwait(true);
                if (vm.HasPiperVoiceLibrary) await vm.RefreshPiperVoiceLibraryAsync().ConfigureAwait(true);
                return vm.SpeechBackendCapability;
            case "voice.device": return await vm.SetVoiceInputDeviceAsync(Text()).ConfigureAwait(true);
            case "voice.model": return await vm.SetSpeechRecognitionModelAsync(Text()).ConfigureAwait(true);
            case "voice.hotkey": return await vm.SetPushToTalkHotkeyAsync(Text()).ConfigureAwait(true);
            case "voice.input": vm.SetVoiceInputEnabled(Flag()); break;
            case "voice.auto": vm.SetVoiceAutoStopEnabled(Flag()); break;
            case "voice.sound": vm.SetVoiceReadySoundEnabled(Flag()); break;
            case "speech": vm.SetSpeechOutputEnabled(Flag()); break;
            case "speech.answers": vm.SetTextResponseSpeechEnabled(Flag()); break;
            case "speech.rate": vm.SetSpeechRate(data.GetProperty("value").GetInt32()); break;
            case "speech.test": return await vm.TestSpeechBackendAsync().ConfigureAwait(true);
            case "voicecenter.fish.balance":
                if (voiceCenter is null) throw new InvalidOperationException("Сервис голоса недоступен.");
                return await voiceCenter.FishBalanceAsync(CancellationToken.None);
            case "voicecenter.fish.free":
                if (voiceCenter is null) throw new InvalidOperationException("Сервис голоса недоступен.");
                return await voiceCenter.SetFishFreeAsync(Flag(),CancellationToken.None);
            case "voicecenter.snapshot":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.GetSnapshotAsync(CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.source":
                if (host.DesktopLauncher is not { CanOpenUrls: true } launcher ||
                    !Uri.TryCreate(Text(), UriKind.Absolute, out var source) ||
                    source is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Host: "fish.audio" or "elevenlabs.io" or "huggingface.co" })
                    throw new InvalidOperationException("Не удалось открыть страницу голоса.");
                launcher.OpenUrl(source);
                return new VoiceOperationResult(true, string.Empty);
            case "voicecenter.search":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.SearchAsync(ParseVoiceProvider(Text("provider")), Text(), CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.provider":
                if (Text() == "piper" && (!File.Exists(vm.PiperExecutablePath) || !File.Exists(vm.PiperVoiceModelPath)))
                    return new VoiceOperationResult(false, "Сначала добавьте модель и нажмите «Выбрать» рядом с её названием.");
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.SelectProviderAsync(ParseVoiceProvider(Text()), CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.install":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.InstallAsync(Text(), ParseVoiceProvider(Text("provider")), OptionalText("artifact"), OptionalText("speaker"), OptionalText("owner"), OptionalText("name"), CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.select":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.SelectVoiceAsync(Text(), ParseVoiceProvider(Text("provider")), OptionalText("artifact"), OptionalText("speaker"), OptionalText("name"), CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.preview":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.PreviewVoiceAsync(Text(), ParseVoiceProvider(Text("provider")), CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.key":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.SetApiKeyAsync(ParseVoiceProvider(Text("provider")), Text(), CancellationToken.None).ConfigureAwait(true);
            case "voicecenter.key.clear":
                if (voiceCenter is null) throw new InvalidOperationException("Voice center недоступен.");
                return await voiceCenter.ClearApiKeyAsync(ParseVoiceProvider(Text("provider")), CancellationToken.None).ConfigureAwait(true);
            case "piper.select":
                string? executable = null;
                if (!File.Exists(vm.PiperExecutablePath) || data.TryGetProperty("pick",out var pick) && pick.ValueKind == JsonValueKind.True)
                {
                    var engines = await PickAsync(() => host.PickAsync("Выберите установленный движок озвучки, которому доверяете", filter: "Piper / audio.cpp / CrispASR (*.exe)"));
                    if (engines.Count != 1 || engines[0] is not { } selectedEngine) return false;
                    executable = selectedEngine;
                }
                if (!vm.SelectPiperVoiceProfile(Text(), executable)) throw new InvalidOperationException(vm.StatusText);
                if (voiceCenter is not null) await voiceCenter.SelectProviderAsync(VoiceProviderKind.Piper,CancellationToken.None);
                return true;
            case "piper.remove": return await vm.RemovePiperVoiceProfileAsync(Text()).ConfigureAwait(true);
            case "piper.import":
                var files = await PickAsync(() => host.PickAsync("Выберите голос Piper", filter: "Piper (*.onnx *.gguf)")).ConfigureAwait(true);
                return files.Count > 0 && files[0] is { } model &&
                    await vm.ImportPiperVoiceAsync(Text(), model).ConfigureAwait(true);
            case "project.chat":
                if (projectChatCancellation is not null) throw new InvalidOperationException("Дождитесь завершения текущего project chat запроса.");
                var chatCancellation = new CancellationTokenSource();
                projectChatCancellation = chatCancellation;
                var selectedProvider=OptionalText("provider")??"";
                var level=Math.Clamp(Int("effort",0),0,3);
                DesktopProjectProvider.Choice.Value=(request,ct)=>chats.ProjectAnswerAsync(selectedProvider,level,request,ct);
                try
                {
                    return await projectChat.SendAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), Text(), ChatAttachments(), chatCancellation.Token, OptionalText("conversationId")).ConfigureAwait(true);
                }
                finally
                {
                    DesktopProjectProvider.Choice.Value=null;
                    if (ReferenceEquals(projectChatCancellation, chatCancellation)) projectChatCancellation = null;
                    chatCancellation.Dispose();
                }
            case "project.chat.cancel": projectChatCancellation?.Cancel(); break;
            case "project.chat.capability": return ProjectChatCapability();
            case "project.chat.conversations": return await projectChat.ListConversationsAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.conversation": return await projectChat.GetConversationAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.conversation.rename": return await projectChat.RenameConversationAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("id"), Text(), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.conversation.delete": return projectChat.DeleteConversation(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("id"));
            case "project.chat.apply": return await projectChat.ApplyProposalAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("proposalId"), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.recovery": return await projectChat.GetApplyRecoveryAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.recovery.rollback": return await projectChat.RollbackInterruptedApplyAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("fingerprint"), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.recovery.acknowledge": return await projectChat.AcknowledgeApplyRecoveryAsync(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("fingerprint"), CancellationToken.None).ConfigureAwait(true);
            case "project.chat.discard": return projectChat.DiscardProposal(TrustedRoot.Create(RequireTrustedProjectRoot()), Text("proposalId"));
            case "models.capability": return models.Capability();
            case "models.catalog": return models.Catalog();
            case "models.install": return models.Install(Text("id"));
            case "models.installRecommended": return models.InstallRecommended();
            case "models.download.cancel": return models.CancelDownload();
            case "api.providers.capability": return apiProviderBridge.Capability();
            case "api.providers.presets": return DesktopApiProviderBridge.Presets();
            case "api.providers.list": return apiProviderBridge.List();
            case "api.providers.upsert": return await apiProviderBridge.UpsertAsync(data).ConfigureAwait(true);
            case "api.providers.delete": return await apiProviderBridge.DeleteAsync(data).ConfigureAwait(true);
            case "api.providers.select": return await apiProviderBridge.SelectAsync(data).ConfigureAwait(true);
            case "api.providers.key.set": return await apiProviderBridge.SetKeyAsync(data).ConfigureAwait(true);
            case "api.providers.key.clear": return await apiProviderBridge.ClearKeyAsync(data).ConfigureAwait(true);
            case "api.providers.test": return await apiProviderBridge.TestAsync(data).ConfigureAwait(true);
            case "models.selection": return DesktopModelBridge.Selection(vm);
            case "models.select": return await DesktopModelBridge.SelectAsync(vm, Text("mode"), OptionalText("mainPath") ?? string.Empty, OptionalText("fastPath") ?? string.Empty, data.GetProperty("fastEnabled").GetBoolean()).ConfigureAwait(true);
            case "media.list":
                return new { choices=host.Sources?.Choices, configured=host.Sources?.Configured == true };
            case "media.save" when host.Sources is { } sources:
                sources.Save(new Artas.Execution.Tools.MediaChoices(data.GetProperty("openverse").GetBoolean(),
                    data.GetProperty("wikimedia").GetBoolean(),data.GetProperty("pinterest").GetBoolean(),data.GetProperty("partner").GetBoolean()));
                return true;
            case "media.key" when host.Sources is { } keyStore:
                keyStore.SetKey(Text().Trim());
                return true;
            case "media.test" when host.Sources is { } pins && host.Gateway is { } privacy:
                return await pins.TestAsync(privacy,Flag(),CancellationToken.None);
            case "media.urls":
                var urls = data.GetProperty("urls").EnumerateArray().Select(i=>i.GetString() ?? "").Take(5).ToArray();
                if (urls.Any(x => x.Length>800 || !Uri.TryCreate(x,UriKind.Absolute,out var url) || url.Scheme!="https"
                    || url.UserInfo.Length!=0 || url.Query.Length!=0 || url.Fragment.Length!=0))
                    throw new InvalidOperationException("Нужны публичные HTTPS-ссылки без параметров.");
                chatImages[chats.Current] = urls;
                return urls.Length;
            case "mcp.catalog" when mcpServers is Artas.Integrations.JsonMcpServerManager catalog:
                if (!data.GetProperty("approved").GetBoolean()) throw new InvalidOperationException("Подтвердите запрос.");
                return await catalog.ReadCatalogAsync(Text("id"),Text("method"),Text("target"),Text("args"),CancellationToken.None);
            case "mcp.manual":
                if (!data.GetProperty("approved").GetBoolean()) throw new InvalidOperationException("Подтвердите вызов инструмента.");
                var parameters = JsonSerializer.Deserialize<Dictionary<string,object?>>(Text("args"));
                if (parameters is null || Text("args").Length > 8192) throw new InvalidOperationException("Проверьте аргументы.");
                return await mcpServers.InvokeToolAsync(Text("id"),Text("target"),parameters,CancellationToken.None);
            case "mcp.capability": return McpCapability();
            case "mcp.servers": return await mcpServers.ListAsync(CancellationToken.None).ConfigureAwait(true);
            case "mcp.tools": return await mcpServers.ListEnabledToolsAsync(CancellationToken.None).ConfigureAwait(true);
            case "mcp.tools.refresh": return await mcpServers.RefreshServerToolsAsync(Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "mcp.server.save":
                await mcpServers.SaveAsync(ParseMcpServer(data), CancellationToken.None).ConfigureAwait(true);
                return true;
            case "mcp.server.delete": return await mcpServers.DeleteAsync(Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "mcp.server.enable": return await mcpServers.SetEnabledAsync(Text("id"), Flag(), CancellationToken.None).ConfigureAwait(true);
            case "mcp.server.test": return await mcpServers.TestConnectionAsync(Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "mcp.server.credential.status": return await mcpServers.GetBearerCredentialStatusAsync(Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "mcp.server.credential.set": return await mcpServers.SetBearerCredentialAsync(Text("id"), Text(), CancellationToken.None).ConfigureAwait(true);
            case "mcp.server.credential.clear": return await mcpServers.ClearBearerCredentialAsync(Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "terminal.capability": return terminal.Capability();
            case "terminal.start": return await terminal.StartAsync(RequireTrustedProjectRoot(), Text("shell"), Int("columns", 100), Int("rows", 30), CancellationToken.None).ConfigureAwait(true);
            case "terminal.snapshot": return terminal.Snapshot(Text("id"));
            case "terminal.read": return await terminal.ReadAsync(Text("id"), Long("after", 0), Int("maxBytes", 32768), Int("waitMs", 1000), CancellationToken.None).ConfigureAwait(true);
            case "terminal.write": return await terminal.WriteAsync(Text("id"), Text(), CancellationToken.None).ConfigureAwait(true);
            case "terminal.resize": return terminal.Resize(Text("id"), Int("columns", 100), Int("rows", 30));
            case "terminal.stop": return await terminal.StopAsync(Text("id"), CancellationToken.None).ConfigureAwait(true);
            case "terminal.close": return terminal.Close(Text("id"));
            case "commands": return await vm.LoadCustomCommandsDocumentAsync().ConfigureAwait(true);
            case "commands.save": return await vm.SaveCustomCommandsDocumentAsync(Text()).ConfigureAwait(true);
            case "island": vm.CompanionEnabled = Flag(); break;
            case "motion": vm.CompanionMotionEnabled = Flag(); break;
            case "cues": vm.SoundCuesEnabled = Flag(); break;
            case "blur": vm.HideOnBlur = Flag(); break;
            case "density":
                vm.SelectedDensity = vm.DensityOptions.Single(x => x.Value == Text());
                await ExecuteAsync(vm.ApplyAppearanceCommand).ConfigureAwait(true); break;
            case "project.create":
            case "folder":
            case "scan":
            case "open":
            case "save":
            case "close":
                if (fileOperation || vm.IsBusy && action == "folder") throw new InvalidOperationException("Дождитесь завершения операции.");
                fileOperation = true;
                try
                {
                    if (action == "folder")
                    {
                        var folders = await PickAsync(() => host.PickAsync("Выберите папку проекта", folder: true)).ConfigureAwait(true);
                        if (folders.Count == 0 || folders[0] is not { } path) return null;
                        vm.TrustedRootPath = TrustedRoot.Create(path).FullPath;
                        await ExecuteAsync(vm.SaveTrustedRootCommand).ConfigureAwait(true);
                        return vm.TrustedRootPath;
                    }
                    var root = vm.TrustedRootPath;
                    if (root.Length == 0 || root != Text("root")) throw new InvalidOperationException("Выберите проект заново.");
                    if(action=="project.create"){await project.CreateAsync(root,Text("name"),data.GetProperty("directory").GetBoolean());return true;}
                    if (action == "scan") return await project.ScanAsync(root).ConfigureAwait(true);
                    if (action == "open") return await project.ReadAsync(root, Text("name"), data.GetProperty("reload").GetBoolean()).ConfigureAwait(true);
                    if (action == "save") await project.SaveAsync(root, Text("name"), Text()).ConfigureAwait(true);
                    else project.Close(Text("name"));
                }
                finally { fileOperation = false; }
                break;
            default: throw new InvalidOperationException("Неизвестная команда интерфейса.");
        }
        return null;
    }

    private static object McpCapability() => new
    {
        available = OperatingSystem.IsWindows(),
        transport = "stdio+streamable-http",
        reason = (string?)null,
        persistentCatalog = true,
        osCredentialStore = true,
        initializeAndToolDiscovery = true,
        persistentRuntime = true,
        discoveryCache = true,
        plannerExposure = true,
        toolInvocation = true,
        exactApprovalForToolCalls = true,
        boundedArgumentsAndOutput = true,
    };

    private static McpServerDefinition ParseMcpServer(JsonElement data)
    {
        static string Text(JsonElement element, string key) => element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
        static bool Bool(JsonElement element, string key) => element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
        var transportText = Text(data, "transport").Replace("-", "_", StringComparison.Ordinal).ToLowerInvariant();
        var transport = transportText is "streamable_http" or "streamablehttp" or "http" ? McpTransportKind.StreamableHttp : McpTransportKind.Stdio;
        var arguments = data.TryGetProperty("args", out var args) && args.ValueKind == JsonValueKind.Array
            ? args.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString() ?? string.Empty).ToArray()
            : [];
        return new McpServerDefinition(
            Text(data, "id"),
            Text(data, "displayName"),
            Text(data, "command"),
            arguments,
            !data.TryGetProperty("enabled", out var enabled) || enabled.GetBoolean(),
            Text(data,"trustLevel") switch
            {
                "readonly" => McpTrustLevel.ReadOnly,
                "confirmed" => McpTrustLevel.ProjectScoped,
                _ => McpTrustLevel.Untrusted,
            },
            Text(data, "workingDirectory").Length == 0 ? null : Text(data, "workingDirectory"),
            data.TryGetProperty("timeoutSeconds", out var timeout) && timeout.TryGetInt32(out var seconds) ? seconds : 30,
            transport,
            Text(data, "url").Length == 0 ? null : Text(data, "url"),
            Bool(data, "useBearerCredential"));
    }

    private object ProjectChatCapability()
    {
        var storage = projectChat.GetStorageState();
        return new
        {
            available = true,
            interaction = "explicit-user-message",
            editFormat = "structured-exact-operations",
            emptyFileInsertion = true,
            maxAttachments = ProjectChatLimits.MaxAttachments,
            maxMessageChars = ProjectChatLimits.MaxMessageChars,
            maxSelectionChars = ProjectChatLimits.MaxSelectionChars,
            maxFileContextChars = ProjectChatLimits.MaxFileContextChars,
            maxInlineFullFileChars = ProjectChatLimits.MaxInlineFullFileChars,
            maxLargeFileExcerptChars = ProjectChatLimits.MaxLargeFileExcerptChars,
            maxSelectionSupplementChars = ProjectChatLimits.MaxSelectionSupplementChars,
            maxStoredProposals = ProjectChatLimits.MaxStoredProposals,
            maxConversations = ProjectChatLimits.MaxConversations,
            maxConversationMessages = ProjectChatLimits.MaxConversationMessages,
            maxConversationHistoryChars = ProjectChatLimits.MaxConversationHistoryChars,
            conversationLifetimeMinutes = storage.Configured ? 0 : (int)ProjectChatLimits.ConversationLifetime.TotalMinutes,
            conversationsExpire = !storage.Configured,
            maxEditOperations = ProjectChatLimits.MaxEditOperations,
            maxTotalEditOperations = ProjectChatLimits.MaxTotalEditOperations,
            maxOperationFindChars = ProjectChatLimits.MaxOperationFindChars,
            maxOperationReplaceChars = ProjectChatLimits.MaxOperationReplaceChars,
            maxTotalOperationChars = ProjectChatLimits.MaxTotalOperationChars,
            proposalLifetimeMinutes = (int)ProjectChatLimits.ProposalLifetime.TotalMinutes,
            writesBeforeAccept = false,
            conversationMemory = true,
            persistentDialogs = storage.Active,
            persistenceConfigured = storage.Configured,
            persistenceMemoryOnly = storage.MemoryOnly,
            persistenceDiagnostic = storage.Diagnostic,
            persistenceSetting = "project_chat_persist",
            persistenceRequiresRestart = true,
            persistenceStorage = "owner-only-local-json",
            multiFileEdits = true,
            fileCreation = true,
            createsParentDirectories = true,
            maxCreatedDirectories = ProjectChatLimits.MaxCreatedDirectories,
            createdDirectoryRollback = "empty-directories-only",
            maxPatchFiles = ProjectChatLimits.MaxAttachments,
            multiFileApply = "write-ahead-journal-preflight-conflict-check-with-best-effort-rollback",
            writeAheadApplyJournal = true,
            applyJournalContainsFileContents = false,
            applyRecovery = "explicit-transparent-rollback",
            automaticCrashRollback = false,
            crashAtomicMultiFileApply = false,
            partialLargeFileEdits = true,
            fastLocalInvalidOutputRetry = "one-strong-local-corrective-retry-no-cloud-fallback",
            externalInvalidOutputRetry = false,
            plannerAccess = false,
        };
    }
}
