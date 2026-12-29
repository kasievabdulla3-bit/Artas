using System.Text.Json;
using Artas.Engine;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using Artas.Presentation.ViewModels;

namespace Artas.UI.Tests;

public sealed class DesktopProjectChatBridgeTests
{
    [Fact]
    public async Task ProjectChatActionsPassBoundedAttachmentsAndRejectWrongRootBeforeSending()
    {
        using var folder = TempProjectFolder.Create();
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([]))) { TrustedRootPath = folder.FullName };
        var chat = new FakeProjectChatService();
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), chat, new FakeMcpServerManager());
        using var correct = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            root = folder.FullName,
            value = "измени файл",
            conversationId = "existing-conversation",
            attachments = new[]
            {
                new { path = "Demo.cs", start = 4, end = 20 },
            },
        }));

        using var empty = JsonDocument.Parse("{}");
        var capabilityJson = JsonSerializer.Serialize(await bridge.RunAsync("project.chat.capability", empty.RootElement, 0));
        Assert.Contains("maxAttachments\":3", capabilityJson);
        Assert.Contains("maxFileContextChars\":8000", capabilityJson);
        Assert.Contains("maxLargeFileExcerptChars\":2000", capabilityJson);
        Assert.Contains("editFormat\":\"structured-exact-operations", capabilityJson);
        Assert.Contains("emptyFileInsertion\":true", capabilityJson);
        Assert.Contains("writesBeforeAccept\":false", capabilityJson);
        Assert.Contains("conversationMemory\":true", capabilityJson);
        Assert.Contains("persistentDialogs\":false", capabilityJson);
        Assert.Contains("maxConversationMessages\":30", capabilityJson);
        Assert.Contains("multiFileEdits\":true", capabilityJson);
        Assert.Contains("maxPatchFiles\":3", capabilityJson);
        Assert.Contains("crashAtomicMultiFileApply\":false", capabilityJson);
        Assert.Contains("writeAheadApplyJournal\":true", capabilityJson);
        Assert.Contains("applyRecovery\":\"explicit-transparent-rollback", capabilityJson);
        Assert.Contains("applyJournalContainsFileContents\":false", capabilityJson);
        Assert.Contains("automaticCrashRollback\":false", capabilityJson);
        Assert.Contains("fileCreation\":true", capabilityJson);
        Assert.Contains("createsParentDirectories\":true", capabilityJson);
        Assert.Contains("maxCreatedDirectories\":6", capabilityJson);
        Assert.Contains("persistenceConfigured\":false", capabilityJson);
        Assert.Contains("persistenceMemoryOnly\":true", capabilityJson);
        Assert.Contains("persistenceSetting\":\"project_chat_persist\"", capabilityJson);
        Assert.Contains("fastLocalInvalidOutputRetry\":\"one-strong-local-corrective-retry-no-cloud-fallback\"", capabilityJson);
        Assert.Contains("externalInvalidOutputRetry\":false", capabilityJson);

        var result = await bridge.RunAsync("project.chat", correct.RootElement, 0);

        Assert.NotNull(result);
        Assert.Equal(1, chat.SendCount);
        Assert.Equal("измени файл", chat.LastMessage);
        Assert.Equal("existing-conversation", chat.LastConversationId);
        var attachment = Assert.Single(chat.LastAttachments!);
        Assert.Equal("Demo.cs", attachment.RelativePath);
        Assert.Equal(4, attachment.SelectionStart);
        Assert.Equal(20, attachment.SelectionEnd);

        using var recoveryAction = JsonDocument.Parse(JsonSerializer.Serialize(new { root = folder.FullName, fingerprint = "exact-state" }));
        Assert.Null(await bridge.RunAsync("project.chat.recovery", recoveryAction.RootElement, 0));
        await bridge.RunAsync("project.chat.recovery.rollback", recoveryAction.RootElement, 0);
        Assert.Equal("exact-state", chat.LastRecoveryFingerprint);
        await bridge.RunAsync("project.chat.recovery.acknowledge", recoveryAction.RootElement, 0);
        Assert.Equal("ack:exact-state", chat.LastRecoveryFingerprint);

        using var wrong = JsonDocument.Parse(JsonSerializer.Serialize(new { root = folder.FullName + "-other", value = "измени файл" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("project.chat", wrong.RootElement, 0));
        Assert.Equal(1, chat.SendCount);
    }

    [Fact]
    public async Task ProjectChatRejectsMalformedOrExcessAttachmentsBeforeSending()
    {
        using var folder = TempProjectFolder.Create();
        var vm = new MainWindowViewModel(new DeterministicCommandOrchestrator(new ToolDispatcher([]))) { TrustedRootPath = folder.FullName };
        var chat = new FakeProjectChatService();
        using var channel = new DesktopChannel();
        var window = new DesktopContext(channel);
        var bridge = new DesktopBridge(window, vm, new DesktopProject(new WorkspaceService(new SafeTextFileStore())), new FakeTerminalSessions(), chat, new FakeMcpServerManager());
        using var excess = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            root = folder.FullName,
            value = "измени файлы",
            attachments = new[]
            {
                new { path = "a.txt" },
                new { path = "b.txt" },
                new { path = "c.txt" },
                new { path = "d.txt" },
            },
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("project.chat", excess.RootElement, 0));
        Assert.Equal(0, chat.SendCount);

        using var invalidSelection = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            root = folder.FullName,
            value = "измени файл",
            conversationId = "existing-conversation",
            attachments = new[] { new { path = "Demo.cs", start = "4", end = 20 } },
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.RunAsync("project.chat", invalidSelection.RootElement, 0));
        Assert.Equal(0, chat.SendCount);
    }

    private sealed class TempProjectFolder : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("artas-chat-bridge-");
        public string FullName => directory.FullName;
        public static TempProjectFolder Create() => new();
        public void Dispose() => directory.Delete(true);
    }

}
