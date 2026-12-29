using System.Text.Json;
using Artas.AI.Contracts;
using Artas.AI.Providers;
using Artas.Core.Configuration;
using Artas.Infrastructure.Skills;
using Artas.Engine;
using Artas.Core.Errors;
using Artas.Core.Privacy;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using Artas.Presentation.ViewModels;

namespace Artas.UI.Tests;

public sealed class DesktopShellTests
{
    private static MainWindowViewModel Model() => new(new DeterministicCommandOrchestrator(new ToolDispatcher([])));
    private static DesktopProject Project() => new(new WorkspaceService(new SafeTextFileStore()));

    [Fact]
    public void SnapshotKeepsCredentialOutOfTheDesktopClient()
    {
        var vm = Model();
        vm.ApiKeyDraft = "never-serialize-this-value";
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, vm, Project(), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager());
        var json = JsonSerializer.Serialize(bridge.State(14), JsonSerializerOptions.Web);
        Assert.DoesNotContain(vm.ApiKeyDraft, json, StringComparison.Ordinal);
        Assert.Contains("\"revision\":14", json, StringComparison.Ordinal);
        Assert.Contains("\"operatorStateText\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownCallsAndOldConfirmationsAreRejected()
    {
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, Model(), Project(), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager());
        using var request = JsonDocument.Parse("""{"revision":7}""");
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("approve", request.RootElement, 8));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("shell", request.RootElement, 8));
    }

    [Fact]
    public void DeepSeekChatActionsRouteToOperatorOnlyWhenActionableAndUnattached()
    {
        Assert.True(DesktopBridge.ShouldUseOperator("создай папку alpha на рабочем столе", "", "deepseek", ""));
        Assert.True(DesktopBridge.ShouldUseOperator("сделай презентацию на тему космос на рабочем столе", "", "deepseek", ""));
        Assert.False(DesktopBridge.ShouldUseOperator("расскажи что такое космос", "", "deepseek", ""));
        Assert.False(DesktopBridge.ShouldUseOperator("создай папку alpha", "attached context", "deepseek", ""));
        Assert.True(DesktopBridge.ShouldUseOperator("создай папку alpha", "", "chat-custom", ""));
    }

    [Fact]
    public async Task DeepSeekChatCreateFolderExecutesThroughOperator()
    {
        var parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "artas-chat-test-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(parent, "created");
        try
        {
            Directory.CreateDirectory(parent);
            var dispatcher = new ToolDispatcher([new CreateFolderToolAction()]);
            var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(dispatcher));
            using var channel = new DesktopChannel();
            var window = new DesktopContext(channel);
            var bridge = new DesktopBridge(window, vm, Project(), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager());
            using var request = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                value = "создай папку " + target,
                context = "",
                provider = "deepseek",
                effort = 0,
            }));

            await bridge.RunAsync("chat.answer", request.RootElement, 0);

            Assert.True(Directory.Exists(target));
        }
        finally
        {
            if (Directory.Exists(parent))
            {
                Directory.Delete(parent, true);
            }
        }
    }

    [Fact]
    public void ConsoleShowsOnlyCurrentOutputAndNeverReplaysTheChat()
    {
        const string history = "> личный вопрос\n\nпредыдущий ответ";
        const string result = history + "\n\n> список файлов\n\nmain.cs\nreadme.md\n\n> очередь: другое\n\nответ";
        Assert.Equal("main.cs\nreadme.md", DesktopBridge.ConsoleResult(history, result, "Готово"));
        Assert.Equal("Жду", DesktopBridge.ConsoleResult(history, history, "Жду"));
        Assert.Equal("Готово", DesktopBridge.ConsoleResult(history, "… ранняя история скрыта\n\nдругой текст", "Готово"));
    }

    [Fact]
    public void QuickCreationAcceptsOneEmptyFileOrDirectoryOnly()
    {
        Assert.Equal(("docs", true), ProjectActions.SimpleCreation("создай папку docs"));
        Assert.Equal(("notes.txt", false), ProjectActions.SimpleCreation("создай файл notes.txt"));
        Assert.Null(ProjectActions.SimpleCreation("удали docs"));
        Assert.Null(ProjectActions.SimpleCreation("создай папку docs и затем удали docs"));
        Assert.Null(ProjectActions.SimpleCreation("создай папку alpha на рабочем столе"));
    }

    [Fact]
    public async Task TreeCreationWritesDirectlyWithinActiveProject()
    {
        var folder = Directory.CreateTempSubdirectory("artas-tree-");
        try
        {
            var root = folder.FullName;
            var project = Project();
            await project.ScanAsync(root);
            await project.CreateAsync(root, "docs", true);
            await project.CreateAsync(root, "docs/Данные.txt", false);
            var file = Path.Combine(root, "docs", "Данные.txt");
            Assert.True(File.Exists(file));
            await File.WriteAllTextAsync(file, "saved", TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<Exception>(() => project.CreateAsync(root, "docs/Данные.txt", false));
            Assert.Equal("saved", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => project.CreateAsync(root, "../escape", true));
            await Assert.ThrowsAsync<InvalidOperationException>(() => project.CreateAsync(root, file, false));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task TabsHaveIndependentRevisionProofsAndRejectStaleSaves()
    {
        var folder = Directory.CreateTempSubdirectory("artas-editor-");
        try
        {
            var root = folder.FullName;
            var first = Path.Combine(root, "first.txt");
            var second = Path.Combine(root, "second.txt");
            await File.WriteAllTextAsync(first, "one", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(second, "two", TestContext.Current.CancellationToken);
            var project = Project();
            await project.ScanAsync(root);
            await Assert.ThrowsAsync<InvalidOperationException>(() => project.ReadAsync(root, "../other.txt", false));
            await project.ReadAsync(root, "first.txt", false);
            await project.ReadAsync(root, "second.txt", false);
            await File.WriteAllTextAsync(first, "external", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<ArtasException>(() => project.SaveAsync(root, "first.txt", "stale"));
            await project.SaveAsync(root, "second.txt", "new");
            Assert.Equal("external", await File.ReadAllTextAsync(first, TestContext.Current.CancellationToken));
            Assert.Equal("new", await File.ReadAllTextAsync(second, TestContext.Current.CancellationToken));
            project.Close("second.txt");
            await Assert.ThrowsAsync<InvalidOperationException>(() => project.SaveAsync(root, "second.txt", "closed"));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("file", "abc.txt", "")]
    [InlineData("folder", "samples", "")]
    [InlineData("delete", "notes.md", "")]
    [InlineData("rename", "notes.md", "different.md")]
    public void ToolbarUsesOneDeterministicOperation(string operation, string source, string destination)
    {
        Assert.NotEmpty(ProjectActions.Command(operation, source, destination));
    }

    [Theory]
    [InlineData("../out")]
    [InlineData(".artas/check")]
    [InlineData("notes.txt затем открой файл x.txt")]
    [InlineData("/etc/passwd")]
    public void ToolbarRejectsSequencesAndPathsOutsideProject(string path)
    {
        Assert.Throws<InvalidOperationException>(() => ProjectActions.Command("file", path, ""));
    }

    [Fact]
    public async Task SwitchingAndDeletingDesktopChatsIsLocalAndNeverWritesProviderKeys()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults());
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel) { ChatDirectory = dir, ApiProviders = catalog };
        try
        {
            var vm = Model();
            var chats = new DesktopChats(window, vm);
            await chats.AddProviderAsync("https://example.org/v1/chat/completions","example","private-key-for-test");
            Assert.DoesNotContain("private-key-for-test",JsonSerializer.Serialize(chats.Providers),StringComparison.Ordinal);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>chats.AddProviderAsync("http://example.org/chat/completions","example","key"));
            vm.Transcript = "> Первая команда\n\nОтвет";
            var id = chats.Current;
            chats.Select("",false);
            Assert.Empty(vm.Transcript);
            vm.Transcript = "> Вторая команда";
            chats.Checkpoint();
            var restored = new DesktopChats(window, Model());
            restored.Select(id,false);
            Assert.Equal(id,restored.Current);
            restored.Select(id,true);
            Assert.Throws<InvalidOperationException>(()=>restored.Select(id,false));
            Assert.Single(Directory.GetFiles(dir,"*.json"));
        }
        finally
        {
            if(Directory.Exists(dir)) Directory.Delete(dir,true);
        }
    }

    [Fact]
    public async Task DirectApiChatEnforcesMonthlyTokenLimitBeforeNetwork()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new DesktopApiProviderBridgeTests.MemoryStore());
        var usagePath = Path.Combine(Path.GetTempPath(), "artas-direct-usage-" + Guid.NewGuid().ToString("N") + ".json");
        var settings = ArtasConfigValidator.CreateDefaults();
        settings["api_monthly_token_limit"] = 1L;
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel)
        {
            ApiProviders = catalog,
            ExplicitGateway = new PrivacyGateway("hybrid", 12000, new PrivacyCustomRules(true, true, true, true, true)),
            ProviderUsageTracker = new Artas.AI.Usage.ProviderUsageTracker(usagePath),
            ProviderSettings = settings,
        };
        try
        {
            var vm = Model();
            var chats = new DesktopChats(window, vm);
            await chats.AddProviderAsync("https://example.org/v1/chat/completions", "example-model", "direct-session-key-1234567890");
            var id = catalog.List().Single(status => status.Definition.Model == "example-model").Definition.Id;

            await chats.SendAsync("hello", string.Empty, id, string.Empty);

            Assert.Contains("месячный лимит токенов", vm.Transcript, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, window.ProviderUsageTracker.MonthUsage(id).Requests);
        }
        finally
        {
            if (File.Exists(usagePath)) File.Delete(usagePath);
        }
    }

    [Fact]
    public async Task DirectProviderAddUsesSharedCatalogSessionKeysAndCanBeRemoved()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new DesktopApiProviderBridgeTests.MemoryStore());
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel) { ApiProviders = catalog };
        var chats = new DesktopChats(window, Model());
        await chats.AddProviderAsync("https://example.org/v1/chat/completions", "example-model", "first-session-key-1234567890");
        await chats.AddProviderAsync("https://example.org/v1/chat/completions", "example-model", "second-session-key-1234567890");

        var matches = catalog.List().Where(status => status.Definition.Endpoint == "https://example.org/v1/chat/completions" && status.Definition.Model == "example-model").ToArray();
        Assert.Single(matches);
        Assert.False(matches[0].Definition.OperatorRoutingAllowed);
        Assert.True(catalog.TryGetKey(matches[0].Definition, out var key));
        Assert.Equal("second-session-key-1234567890", key);

        var serialized = JsonSerializer.Serialize(chats.Providers);
        Assert.Contains("operatorRoutingAllowed\":false", serialized);
        Assert.DoesNotContain("second-session-key", serialized);

        await catalog.ClearKeyAsync(matches[0].Definition.Id, TestContext.Current.CancellationToken);
        Assert.Equal("[]", JsonSerializer.Serialize(chats.Providers));

        await chats.RemoveProviderAsync(matches[0].Definition.Id);
        Assert.Empty(catalog.List().Where(status => status.Definition.Id == matches[0].Definition.Id));
    }

    [Fact]
    public async Task DirectApiChatUsesManualBoundaryIndependentOfAutoRules()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults());
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel)
        {
            ApiProviders = catalog,
            Gateway = new PrivacyGateway("custom", 12000, new PrivacyCustomRules(false, true, true, false, false)),
            ExplicitGateway = new PrivacyGateway("local_only", 12000, new PrivacyCustomRules(false, true, true, false, false))
        };
        var vm = Model();
        var chats = new DesktopChats(window, vm);
        await chats.AddProviderAsync("https://example.org/v1/chat/completions", "example-model", "private-key-for-test");
        using var providers = JsonDocument.Parse(JsonSerializer.Serialize(chats.Providers));
        var id = providers.RootElement[0].GetProperty("id").GetString()!;

        await chats.SendAsync("hello", string.Empty, id, string.Empty);

        Assert.Contains("local_only", vm.Transcript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SkillBridgeImportsListsDisablesAndDeletesPersistentSkills()
    {
        var directory = Directory.CreateTempSubdirectory("artas-skill-bridge-");
        try
        {
            using var library = new JsonArtasSkillLibrary(Path.Combine(directory.FullName, "skills.json"));
            var bridge = new DesktopSkillBridge(library);
            using var importJson = JsonDocument.Parse("""{"name":"Review style","value":"Answer concisely."}""");
            var imported = await bridge.ImportAsync(importJson.RootElement);
            var importedJson = JsonSerializer.Serialize(imported, JsonSerializerOptions.Web);
            Assert.Contains("Review style", importedJson, StringComparison.Ordinal);
            using var listDoc = JsonDocument.Parse(JsonSerializer.Serialize(await bridge.ListAsync(), JsonSerializerOptions.Web));
            var skill = listDoc.RootElement.GetProperty("skills")[0];
            var id = skill.GetProperty("id").GetString()!;
            Assert.True(skill.GetProperty("enabled").GetBoolean());

            using var disableJson = JsonDocument.Parse("""{"id":"missing","enabled":false}""");
            var missing = await bridge.SetEnabledAsync(disableJson.RootElement);
            Assert.Contains("false", JsonSerializer.Serialize(missing, JsonSerializerOptions.Web), StringComparison.Ordinal);
            using var deleteJson = JsonDocument.Parse("{\"id\":\"" + id + "\"}");
            var deleted = await bridge.RemoveAsync(deleteJson.RootElement);
            Assert.Contains("removed", JsonSerializer.Serialize(deleted, JsonSerializerOptions.Web), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task EnabledPersistentSkillReachesGeneralChatPromptAndDisabledSkillDoesNot()
    {
        var directory = Directory.CreateTempSubdirectory("artas-skill-chat-");
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        try
        {
            using var library = new JsonArtasSkillLibrary(Path.Combine(directory.FullName, "skills.json"));
            var imported = await library.ImportAsync("Review style", "Always mention reversible options.", TestContext.Current.CancellationToken);
            Assert.True(imported.Success, imported.Message);
            var reasoning = new CaptureReasoningProvider();
            window.Skills = library;
            window.ChatProvider = reasoning;
            var vm = Model();
            var chats = new DesktopChats(window, vm);

            await chats.SendAsync("hello", string.Empty, string.Empty, string.Empty);
            Assert.Contains("Always mention reversible options.", reasoning.LastRequest!.Prompt, StringComparison.Ordinal);
            Assert.Contains("Review style", reasoning.LastRequest.Prompt, StringComparison.Ordinal);

            Assert.True((await library.SetEnabledAsync(imported.Profile!.Id, false, TestContext.Current.CancellationToken)).Success);
            await chats.SendAsync("again", string.Empty, string.Empty, string.Empty);
            Assert.DoesNotContain("Always mention reversible options.", reasoning.LastRequest!.Prompt, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task GeneralChatPromptCarriesJarvisStyleBeforeUserRequest()
    {
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var reasoning = new CaptureReasoningProvider();
        window.ChatProvider = reasoning;
        var chats = new DesktopChats(window, Model());

        await chats.SendAsync("hello", string.Empty, string.Empty, string.Empty);

        var prompt = reasoning.LastRequest!.Prompt;
        Assert.Contains("Jarvis", prompt, StringComparison.Ordinal);
        Assert.Contains("сэр", prompt, StringComparison.Ordinal);
        Assert.True(prompt.IndexOf("Запрос пользователя", StringComparison.Ordinal) > prompt.IndexOf("Jarvis", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplicationIndexStateIsHonestAndRescanRequiresBackend()
    {
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, Model(), Project(), new FakeTerminalSessions(), new FakeProjectChatService(), new FakeMcpServerManager());
        var json = JsonSerializer.Serialize(bridge.State(0), JsonSerializerOptions.Web);
        Assert.Contains("\"applicationIndexScanning\":false", json, StringComparison.Ordinal);
        Assert.Contains("applicationIndexStatus", json, StringComparison.Ordinal);
        using var request = JsonDocument.Parse("{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("apps.rescan", request.RootElement, 0));
    }

    private sealed class CaptureReasoningProvider : IReasoningProvider
    {
        public ReasoningRequest? LastRequest { get; private set; }

        public ReasoningMode Mode => ReasoningMode.StrongLocal;

        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new ReasoningResponse("ok", ReasoningMode.StrongLocal, "capture", false));
        }
    }
}
