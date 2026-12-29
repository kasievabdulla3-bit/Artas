using Artas.Execution.ProjectChat;
using Xunit;

namespace Artas.Core.Tests.ProjectChat;

public sealed class JsonProjectChatConversationStoreTests
{
    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("artas-chat-store-");
        public string FullName => directory.FullName;
        public void Dispose() => directory.Delete(true);
    }

    [Fact]
    public void StoreRoundTripsBoundedConversationWithOwnerOnlyAtomicFile()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.FullName, "conversations.json");
        var store = new JsonProjectChatConversationStore(path);
        var created = new DateTimeOffset(2026, 12, 24, 1, 2, 3, TimeSpan.Zero);
        var conversation = new ProjectChatStoredConversation(
            "abcdef123456",
            "Разбор",
            directory.FullName,
            [
                new ProjectChatConversationMessage("user", "первый\nвопрос", created, [new ProjectChatAttachment("Demo.cs", 2, 8)], null),
                new ProjectChatConversationMessage("assistant", "ответ", created.AddSeconds(1), [], "proposal123"),
            ],
            2,
            created,
            created.AddSeconds(1));

        Assert.True(store.TrySave([conversation], out var diagnostic));
        Assert.Equal(string.Empty, diagnostic);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        var loaded = new JsonProjectChatConversationStore(path).Load();

        Assert.False(loaded.Degraded);
        var actual = Assert.Single(loaded.Conversations);
        Assert.Equal(conversation.Id, actual.Id);
        Assert.Equal(conversation.Title, actual.Title);
        Assert.Equal(conversation.RootPath, actual.RootPath);
        Assert.Equal(2, actual.OmittedOlderMessages);
        Assert.Equal(2, actual.Messages.Count);
        Assert.Equal("первый\nвопрос", actual.Messages[0].Text);
        var attachment = Assert.Single(actual.Messages[0].Attachments);
        Assert.Equal("Demo.cs", attachment.RelativePath);
        Assert.Equal(2, attachment.SelectionStart);
        Assert.Equal(8, attachment.SelectionEnd);
        Assert.Equal("proposal123", actual.Messages[1].ProposalId);
    }

    [Fact]
    public void CorruptStoreIsQuarantinedInsteadOfSilentlyOverwritten()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.FullName, "conversations.json");
        File.WriteAllText(path, "{not valid json");
        var store = new JsonProjectChatConversationStore(path);

        var loaded = store.Load();

        Assert.True(loaded.Degraded);
        Assert.Empty(loaded.Conversations);
        Assert.False(File.Exists(path));
        Assert.True(Directory.GetFiles(directory.FullName, "conversations.json.corrupt*").Length == 1);
        Assert.Contains("quarantine", loaded.Diagnostic, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MalformedSchemaIsRejectedAsCorrupt()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.FullName, "conversations.json");
        File.WriteAllText(path, "{\"schema_version\":1,\"conversations\":[{\"id\":\"x\"}]}");

        var loaded = new JsonProjectChatConversationStore(path).Load();

        Assert.True(loaded.Degraded);
        Assert.Empty(loaded.Conversations);
    }
}
