using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Artas.AI.Contracts;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Workspace;
using Artas.Execution.ProjectChat;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Workspace;
using Xunit;

namespace Artas.Core.Tests.ProjectChat;

public sealed class ProjectChatServiceTests
{
    [Fact]
    public async Task ProjectChatCreatesMemoryOnlyProposalAndAppliesItWithOriginalProof()
    {
        using var fixture = new Fixture();
        var original = "namespace Demo;\n\npublic static class Demo\n{\n    public static int Value() => 1;\n}\n";
        var replacement = original.Replace("=> 1", "=> 2", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), original, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse(
            "Предлагаю изменить результат.",
            true,
            "Demo.cs",
            Operation("public static int Value() => 1;", "public static int Value() => 2;")), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "исправь возвращаемое значение", [new ProjectChatAttachment("Demo.cs", 0, 20)], TestContext.Current.CancellationToken);

        Assert.Equal("Предлагаю изменить результат.", result.AssistantText);
        Assert.NotNull(result.Proposal);
        Assert.False(result.UsedExternalProvider);
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Path("Demo.cs"), TestContext.Current.CancellationToken));
        var request = Assert.Single(provider.Requests);
        Assert.True(request.PrivacySensitive);
        Assert.Contains("full_file_included=\"true\"", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("<user_selection>", request.Prompt, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(request.Prompt, "namespace Demo;"));
        Assert.Contains("exact edit operations", request.Prompt, StringComparison.Ordinal);
        Assert.NotNull(request.ResponseJsonSchema);

        var proposal = result.Proposal!;
        Assert.Equal("Demo.cs", proposal.Files.Single().RelativePath);
        Assert.Equal(original, proposal.Files.Single().OriginalText);
        Assert.Equal(replacement, proposal.Files.Single().ProposedText);
        Assert.NotEqual(string.Empty, proposal.Files.Single().OriginalContentFingerprint);

        var saved = await service.ApplyProposalAsync(fixture.Root, proposal.Id, TestContext.Current.CancellationToken);
        Assert.Equal(replacement, saved.Files.Single().Text);
        Assert.Equal(replacement, await File.ReadAllTextAsync(fixture.Path("Demo.cs"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
        Assert.False(service.DiscardProposal(fixture.Root, proposal.Id));
    }

    [Fact]
    public async Task EmptyFileExactOperationPreviewsThenInsertsContent()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("empty.txt"), string.Empty, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse(
            "Заполнить пустой файл.",
            true,
            "empty.txt",
            Operation("", "hello\n")), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "заполни пустой файл", [new ProjectChatAttachment("empty.txt")], TestContext.Current.CancellationToken);

        Assert.NotNull(result.Proposal);
        Assert.Equal("hello\n", result.Proposal!.Files.Single().ProposedText);
        Assert.Equal(string.Empty, await File.ReadAllTextAsync(fixture.Path("empty.txt"), TestContext.Current.CancellationToken));

        await service.ApplyProposalAsync(fixture.Root, result.Proposal.Id, TestContext.Current.CancellationToken);
        Assert.Equal("hello\n", await File.ReadAllTextAsync(fixture.Path("empty.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EmptyFindIsRejectedForNonemptyFilesAndReplaceAll()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("nonempty.txt"), "existing", TestContext.Current.CancellationToken);
        var nonemptyProvider = new FakeReasoningProvider(ModelResponse(
            "Неправильная правка.",
            true,
            "nonempty.txt",
            Operation("", "inserted")), usedExternal: false);
        var nonemptyService = Fixture.Service(nonemptyProvider);

        var nonemptyError = await Assert.ThrowsAsync<ArtasException>(() => nonemptyService.SendAsync(fixture.Root, "измени файл", [new ProjectChatAttachment("nonempty.txt")], TestContext.Current.CancellationToken));
        Assert.Equal(ArtasErrorCode.InvalidInput, nonemptyError.Code);
        Assert.Equal("existing", await File.ReadAllTextAsync(fixture.Path("nonempty.txt"), TestContext.Current.CancellationToken));

        await File.WriteAllTextAsync(fixture.Path("empty.txt"), string.Empty, TestContext.Current.CancellationToken);
        var replaceAllProvider = new FakeReasoningProvider(ModelResponse(
            "Неправильная правка.",
            true,
            "empty.txt",
            Operation("", "inserted", all: true)), usedExternal: false);
        var replaceAllService = Fixture.Service(replaceAllProvider);

        var replaceAllError = await Assert.ThrowsAsync<ArtasException>(() => replaceAllService.SendAsync(fixture.Root, "заполни файл", [new ProjectChatAttachment("empty.txt")], TestContext.Current.CancellationToken));
        Assert.Equal(ArtasErrorCode.InvalidInput, replaceAllError.Code);
        Assert.Equal(string.Empty, await File.ReadAllTextAsync(fixture.Path("empty.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MultiFileProposalPreviewsThenAppliesAllAttachedFiles()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("b.txt"), "beta", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(MultiFileModelResponse(
            "Обновить оба файла.",
            FileChange("a.txt", Operation("alpha", "one")),
            FileChange("b.txt", Operation("beta", "two"))), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(
            fixture.Root,
            "измени оба файла",
            [new ProjectChatAttachment("a.txt"), new ProjectChatAttachment("b.txt")],
            TestContext.Current.CancellationToken);

        Assert.NotNull(result.Proposal);
        var proposal = result.Proposal!;
        Assert.Equal(2, proposal.Files.Count);
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("beta", await File.ReadAllTextAsync(fixture.Path("b.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("one", proposal.Files[0].ProposedText);
        Assert.Equal("two", proposal.Files[1].ProposedText);

        var applied = await service.ApplyProposalAsync(fixture.Root, proposal.Id, TestContext.Current.CancellationToken);

        Assert.Equal(2, applied.Files.Count);
        Assert.Equal("one", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("two", await File.ReadAllTextAsync(fixture.Path("b.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MultiFileApplyPreflightConflictWritesNoFiles()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("b.txt"), "beta", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(MultiFileModelResponse(
            "Обновить оба файла.",
            FileChange("a.txt", Operation("alpha", "one")),
            FileChange("b.txt", Operation("beta", "two"))), usedExternal: false);
        var service = Fixture.Service(provider);
        var result = await service.SendAsync(
            fixture.Root,
            "измени оба файла",
            [new ProjectChatAttachment("a.txt"), new ProjectChatAttachment("b.txt")],
            TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("b.txt"), "external", TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("external", await File.ReadAllTextAsync(fixture.Path("b.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MultiFileApplyRollsBackEarlierFilesWhenLaterWriteConflicts()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("b.txt"), "beta", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(MultiFileModelResponse(
            "Обновить оба файла.",
            FileChange("a.txt", Operation("alpha", "one")),
            FileChange("b.txt", Operation("beta", "two"))), usedExternal: false);
        var workspace = new ConflictOnSaveWorkspace(new WorkspaceService(new SafeTextFileStore()), "b.txt", "external");
        var service = new ProjectChatService(workspace, provider);
        var result = await service.SendAsync(
            fixture.Root,
            "измени оба файла",
            [new ProjectChatAttachment("a.txt"), new ProjectChatAttachment("b.txt")],
            TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.Contains("восстановлены", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("external", await File.ReadAllTextAsync(fixture.Path("b.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreatedFileProposalPreviewsThenCreatesWithoutOverwrite()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "Создать заметку.",
            [],
            [CreatedFile("notes/new.txt", "hello\n")]), usedExternal: false);
        Directory.CreateDirectory(fixture.Path("notes"));
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "создай notes/new.txt", [], TestContext.Current.CancellationToken);

        var proposal = result.Proposal!;
        Assert.Empty(proposal.Files);
        var created = Assert.Single(proposal.CreatedFiles);
        Assert.Equal("notes/new.txt", created.RelativePath);
        Assert.Equal("hello\n", created.Content);
        Assert.False(File.Exists(fixture.Path("notes/new.txt")));

        var applied = await service.ApplyProposalAsync(fixture.Root, proposal.Id, TestContext.Current.CancellationToken);

        var saved = Assert.Single(applied.Files);
        Assert.Equal("hello\n", saved.Text);
        Assert.Equal("hello\n", await File.ReadAllTextAsync(fixture.Path("notes/new.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MixedEditAndCreatePatchAppliesBothKinds()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "Изменить и создать.",
            [FileChange("a.txt", Operation("alpha", "one"))],
            [CreatedFile("created.md", "# Created\n")]), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "измени a.txt и создай created.md", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken);

        Assert.Single(result.Proposal!.Files);
        Assert.Single(result.Proposal.CreatedFiles);
        await service.ApplyProposalAsync(fixture.Root, result.Proposal.Id, TestContext.Current.CancellationToken);
        Assert.Equal("one", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("# Created\n", await File.ReadAllTextAsync(fixture.Path("created.md"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreationRejectsExistingTargetButPlansMissingParentDirectoriesWithoutWriting()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("existing.txt"), "original", TestContext.Current.CancellationToken);
        var existing = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("bad", [], [CreatedFile("existing.txt", "overwrite")]), usedExternal: false));
        await Assert.ThrowsAsync<ArtasException>(() => existing.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken));
        Assert.Equal("original", await File.ReadAllTextAsync(fixture.Path("existing.txt"), TestContext.Current.CancellationToken));

        var missingParent = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("create nested", [], [CreatedFile("missing/new.txt", "content")]), usedExternal: false));
        var result = await missingParent.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken);
        Assert.Equal("missing", Assert.Single(result.Proposal!.CreatedDirectories).RelativePath);
        Assert.False(File.Exists(fixture.Path("missing/new.txt")));
        Assert.False(Directory.Exists(fixture.Path("missing")));
    }

    [Fact]
    public async Task NestedCreationAppliesParentDirectoriesBeforeFile()
    {
        using var fixture = new Fixture();
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("create nested", [], [CreatedFile("missing/inner/new.txt", "content")]), usedExternal: false));
        var result = await service.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken);

        Assert.Equal(["missing", "missing/inner"], result.Proposal!.CreatedDirectories.Select(static directory => directory.RelativePath).ToArray());
        await service.ApplyProposalAsync(fixture.Root, result.Proposal.Id, TestContext.Current.CancellationToken);

        Assert.Equal("content", await File.ReadAllTextAsync(fixture.Path("missing/inner/new.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FailedNestedCreationRollbackRestoresEditAndRemovesEmptyCreatedDirectories()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "mixed",
            [FileChange("a.txt", Operation("alpha", "one"))],
            [CreatedFile("missing/inner/new.txt", "content")]), usedExternal: false);
        var service = new ProjectChatService(new ThrowOnCreateWorkspace(new WorkspaceService(new SafeTextFileStore()), "missing/inner/new.txt"), provider);
        var result = await service.SendAsync(fixture.Root, "edit and create", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Contains("восстановлены", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(fixture.Path("missing")), "created parent directories should be rolled back in reverse order");
    }

    [Fact]
    public async Task NestedCreationPreflightRejectsChangedParentStructureBeforeAnyWrite()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse(
            "mixed",
            [FileChange("a.txt", Operation("alpha", "one"))],
            [CreatedFile("missing/inner/new.txt", "content")]), usedExternal: false));
        var result = await service.SendAsync(fixture.Root, "edit and create", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken);
        Directory.CreateDirectory(fixture.Path("missing"));

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(fixture.Path("missing/inner/new.txt")));
    }

    [Fact]
    public async Task NestedCreationRejectsParentOccupiedByFileWithoutWriting()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("blocked"), "file", TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("bad", [], [CreatedFile("blocked/new.txt", "content")]), usedExternal: false));

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.False(File.Exists(fixture.Path("blocked/new.txt")));
    }

    [Fact]
    public async Task MixedPatchPreflightRejectsExternallyCreatedTargetBeforeAnyWrite()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "mixed",
            [FileChange("a.txt", Operation("alpha", "one"))],
            [CreatedFile("created.md", "created")]), usedExternal: false);
        var service = Fixture.Service(provider);
        var result = await service.SendAsync(fixture.Root, "edit and create", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("created.md"), "external", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("external", await File.ReadAllTextAsync(fixture.Path("created.md"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreationRollbackNeverDeletesExternallyModifiedNewFile()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "create two",
            [],
            [CreatedFile("one.txt", "one"), CreatedFile("two.txt", "two")]), usedExternal: false);
        var workspace = new TamperAndConflictOnCreateWorkspace(new WorkspaceService(new SafeTextFileStore()), "two.txt", "one.txt");
        var service = new ProjectChatService(workspace, provider);
        var result = await service.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.Contains("rollback не удался", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal("external-edit", await File.ReadAllTextAsync(fixture.Path("one.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("external", await File.ReadAllTextAsync(fixture.Path("two.txt"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
        var recovery = await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.NotNull(recovery);
        Assert.Equal(ProjectChatApplyJournalStore.StatusRollbackIncomplete, recovery!.Status);
        Assert.False(recovery.FullyRolledBack);
        Assert.All(recovery.Entries, entry => Assert.False(entry.CanRollback));
    }

    [Fact]
    public async Task PostWriteSaveFailureIsDetectedAndRolledBackInsteadOfLosingJournal()
    {
        using var fixture = new Fixture();
        const string original = "one\r\ntwo\r\n";
        await File.WriteAllTextAsync(fixture.Path("a.txt"), original, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "edit",
            [FileChange("a.txt", Operation("one\ntwo", "one\nTWO"))],
            []), usedExternal: false);
        var workspace = new ThrowAfterSuccessfulSaveWorkspace(new WorkspaceService(new SafeTextFileStore()));
        var service = new ProjectChatService(workspace, provider);
        var result = await service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.Contains("восстановлены", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
    }

    [Fact]
    public async Task InterruptedApplyRecoveryRestoresEditedBackupAndDeletesUnchangedCreatedFile()
    {
        using var fixture = new Fixture();
        const string original = "alpha\n";
        const string proposed = "gamma\n";
        const string createdContent = "created\n";
        await File.WriteAllTextAsync(fixture.Path("a.txt"), original, TestContext.Current.CancellationToken);
        var backup = await TrustedBackupCatalog.CreateBackupAsync(fixture.Root, "a.txt", "test", TestContext.Current.CancellationToken);
        Assert.Equal(Hash(original), backup.Sha256);
        await File.WriteAllTextAsync(fixture.Path("a.txt"), proposed, TestContext.Current.CancellationToken);
        Directory.CreateDirectory(fixture.Path("newdir/inner"));
        await File.WriteAllTextAsync(fixture.Path("created.txt"), createdContent, TestContext.Current.CancellationToken);
        var journal = new ProjectChatApplyJournal(
            ProjectChatApplyJournalStore.SchemaVersion,
            "journal-test",
            "proposal-test",
            ProjectChatApplyJournalStore.StatusActive,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            [
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindEdit,
                    "a.txt",
                    backup.Sha256,
                    backup.Size,
                    backup.MtimeTicks,
                    Hash(proposed),
                    backup.Id,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreateDirectory,
                    "newdir",
                    null,
                    null,
                    null,
                    null,
                    null,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreateDirectory,
                    "newdir/inner",
                    null,
                    null,
                    null,
                    null,
                    null,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreate,
                    "created.txt",
                    null,
                    null,
                    null,
                    Hash(createdContent),
                    null,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
            ]);
        await ProjectChatApplyJournalStore.BeginAsync(fixture.Root, journal, TestContext.Current.CancellationToken);
        var roundTripped = await ProjectChatApplyJournalStore.LoadAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.Equal(journal.Id, roundTripped?.Id);
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("unused", [], []), usedExternal: false));

        var recovery = await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken);

        Assert.NotNull(recovery);
        Assert.True(recovery!.FullyApplied);
        Assert.False(recovery.FullyRolledBack);
        Assert.Equal(4, recovery.Entries.Count);
        Assert.True(recovery.Entries[0].CanRollback);
        Assert.False(recovery.Entries[1].CanRollback, "the outer directory initially contains the inner directory");
        Assert.True(recovery.Entries[2].CanRollback);
        Assert.True(recovery.Entries[3].CanRollback);
        await Assert.ThrowsAsync<ArtasException>(() => service.RollbackInterruptedApplyAsync(fixture.Root, "wrong", TestContext.Current.CancellationToken));
        await File.WriteAllTextAsync(fixture.Path("newdir/inner/external.txt"), "external", TestContext.Current.CancellationToken);
        var changedRecovery = await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.NotNull(changedRecovery);
        Assert.NotEqual(recovery.Fingerprint, changedRecovery!.Fingerprint);
        await Assert.ThrowsAsync<ArtasException>(() => service.RollbackInterruptedApplyAsync(fixture.Root, recovery.Fingerprint, TestContext.Current.CancellationToken));
        File.Delete(fixture.Path("newdir/inner/external.txt"));

        var rollback = await service.RollbackInterruptedApplyAsync(fixture.Root, recovery.Fingerprint, TestContext.Current.CancellationToken);

        Assert.True(rollback.FullyRolledBack);
        Assert.True(rollback.Cleared);
        Assert.Empty(rollback.Conflicts);
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(fixture.Path("created.txt")));
        Assert.False(Directory.Exists(fixture.Path("newdir")));
        Assert.False(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
        Assert.Null(await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExistingInterruptedApplyJournalBlocksNewPatchBeforeAnyWrite()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        var journal = new ProjectChatApplyJournal(
            ProjectChatApplyJournalStore.SchemaVersion,
            "journal-test",
            "proposal-test",
            ProjectChatApplyJournalStore.StatusActive,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            [
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreate,
                    "old-created.txt",
                    null,
                    null,
                    null,
                    Hash("old\n"),
                    null,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
            ]);
        await ProjectChatApplyJournalStore.BeginAsync(fixture.Root, journal, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(PatchModelResponse("edit", [FileChange("a.txt", Operation("alpha", "one"))], []), usedExternal: false);
        var service = Fixture.Service(provider);
        var result = await service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.Contains("crash recovery", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CorruptApplyJournalIsRejectedInsteadOfSilentlyOverwritten()
    {
        using var fixture = new Fixture();
        var journal = new ProjectChatApplyJournal(
            ProjectChatApplyJournalStore.SchemaVersion,
            "journal-test",
            "proposal-test",
            ProjectChatApplyJournalStore.StatusActive,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            [
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreate,
                    "created.txt",
                    null,
                    null,
                    null,
                    Hash("created\n"),
                    null,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
            ]);
        await ProjectChatApplyJournalStore.BeginAsync(fixture.Root, journal, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(ProjectChatApplyJournalStore.JournalPath(fixture.Root), "{}", TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => ProjectChatApplyJournalStore.LoadAsync(fixture.Root, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.BackupMetadataInvalid, error.Code);
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("unused", [], []), usedExternal: false));
        var recovery = await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken);
        Assert.NotNull(recovery);
        Assert.True(recovery!.Corrupt);
        Assert.True(recovery.RequiresAttention);
        await Assert.ThrowsAsync<ArtasException>(() => service.RollbackInterruptedApplyAsync(fixture.Root, recovery.Fingerprint, TestContext.Current.CancellationToken));
        Assert.True(await service.AcknowledgeApplyRecoveryAsync(fixture.Root, recovery.Fingerprint, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
    }

    [Fact]
    public async Task ApplyRecoveryAcknowledgeRequiresExactFingerprintBeforeClearing()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("created.txt"), "created\n", TestContext.Current.CancellationToken);
        var journal = new ProjectChatApplyJournal(
            ProjectChatApplyJournalStore.SchemaVersion,
            "journal-test",
            "proposal-test",
            ProjectChatApplyJournalStore.StatusCompleted,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            [
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreate,
                    "created.txt",
                    null,
                    null,
                    null,
                    Hash("created\n"),
                    null,
                    ProjectChatApplyJournalStore.EntryWritten,
                    null,
                    null,
                    null),
            ]);
        await ProjectChatApplyJournalStore.BeginAsync(fixture.Root, journal, TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("unused", [], []), usedExternal: false));
        var recovery = await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArtasException>(() => service.AcknowledgeApplyRecoveryAsync(fixture.Root, "wrong", TestContext.Current.CancellationToken));
        Assert.True(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));

        Assert.True(await service.AcknowledgeApplyRecoveryAsync(fixture.Root, recovery!.Fingerprint, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
        Assert.Equal("created\n", await File.ReadAllTextAsync(fixture.Path("created.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InterruptedApplyRecoveryKeepsExternallyModifiedCreatedFile()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("created.txt"), "external", TestContext.Current.CancellationToken);
        var journal = new ProjectChatApplyJournal(
            ProjectChatApplyJournalStore.SchemaVersion,
            "journal-test",
            "proposal-test",
            ProjectChatApplyJournalStore.StatusActive,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            [
                new ProjectChatApplyJournalEntry(
                    ProjectChatApplyJournalStore.KindCreate,
                    "created.txt",
                    null,
                    null,
                    null,
                    Hash("created\n"),
                    null,
                    ProjectChatApplyJournalStore.EntryPending,
                    null,
                    null,
                    null),
            ]);
        await ProjectChatApplyJournalStore.BeginAsync(fixture.Root, journal, TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider(PatchModelResponse("unused", [], []), usedExternal: false));
        var recovery = await service.GetApplyRecoveryAsync(fixture.Root, TestContext.Current.CancellationToken);

        var rollback = await service.RollbackInterruptedApplyAsync(fixture.Root, recovery!.Fingerprint, TestContext.Current.CancellationToken);

        Assert.False(rollback.FullyRolledBack);
        Assert.False(rollback.Cleared);
        Assert.Single(rollback.Conflicts);
        Assert.Equal("external", await File.ReadAllTextAsync(fixture.Path("created.txt"), TestContext.Current.CancellationToken));
        Assert.True(File.Exists(ProjectChatApplyJournalStore.JournalPath(fixture.Root)));
    }

    [Fact]
    public async Task DuplicateCanonicalCreationPathsAreRejected()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "bad",
            [],
            [CreatedFile("new.txt", "one"), CreatedFile("./new.txt", "two")]), usedExternal: false);
        var service = Fixture.Service(provider);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken));

        Assert.Contains("несколько change sets", error.UserMessage, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Path("new.txt")));
    }

    [Fact]
    public async Task CreationRollbackDeletesOnlyFilesCreatedByFailedPatch()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(PatchModelResponse(
            "create two",
            [],
            [CreatedFile("one.txt", "one"), CreatedFile("two.txt", "two")]), usedExternal: false);
        var workspace = new ConflictOnCreateWorkspace(new WorkspaceService(new SafeTextFileStore()), "two.txt", "external");
        var service = new ProjectChatService(workspace, provider);
        var result = await service.SendAsync(fixture.Root, "create", [], TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.FileConflict, error.Code);
        Assert.False(File.Exists(fixture.Path("one.txt")));
        Assert.Equal("external", await File.ReadAllTextAsync(fixture.Path("two.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DuplicateMultiFileChangeSetsAreRejectedWithoutWriting()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha beta", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(MultiFileModelResponse(
            "bad",
            FileChange("a.txt", Operation("alpha", "one")),
            FileChange("a.txt", Operation("beta", "two"))), usedExternal: false);
        var service = Fixture.Service(provider);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken));

        Assert.Contains("несколько change sets", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal("alpha beta", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ApplyRejectsExternalModificationInsteadOfOverwritingIt()
    {
        using var fixture = new Fixture();
        var original = "one\n";
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), original, TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider(ModelResponse("edit", true, "notes.txt", Operation("one\n", "two\n")), usedExternal: false));
        var result = await service.SendAsync(fixture.Root, "change it", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), "external\n", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal!.Id, TestContext.Current.CancellationToken));

        Assert.Equal("external\n", await File.ReadAllTextAsync(fixture.Path("notes.txt"), TestContext.Current.CancellationToken));
        Assert.True(service.DiscardProposal(fixture.Root, result.Proposal!.Id));
    }

    [Fact]
    public async Task UnattachedOrUnchangedModelEditsAreRejectedWithoutWriting()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("a.txt"), "alpha", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("b.txt"), "beta", TestContext.Current.CancellationToken);
        var unattached = Fixture.Service(new FakeReasoningProvider(ModelResponse("bad", true, "b.txt", Operation("beta", "changed")), usedExternal: false));
        var error = await Assert.ThrowsAsync<ArtasException>(() => unattached.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken));
        Assert.Contains("не прикладывал", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal("beta", await File.ReadAllTextAsync(fixture.Path("b.txt"), TestContext.Current.CancellationToken));

        var unchanged = Fixture.Service(new FakeReasoningProvider(ModelResponse("bad", true, "a.txt", Operation("alpha", "alpha")), usedExternal: false));
        await Assert.ThrowsAsync<ArtasException>(() => unchanged.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("a.txt")], TestContext.Current.CancellationToken));
        Assert.Equal("alpha", await File.ReadAllTextAsync(fixture.Path("a.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InvalidStructuredOutputNeverCreatesAProposal()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), "one", TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider("not json", usedExternal: false));

        await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken));
        Assert.Equal("one", await File.ReadAllTextAsync(fixture.Path("notes.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InvalidFastLocalOutputGetsOneStrongLocalCorrectiveRetry()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), "one", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider("not json", usedExternal: false)
        {
            SecondResponseText = PatchModelResponse("fixed", [FileChange("notes.txt", Operation("one", "two"))], []),
            SecondActualMode = ReasoningMode.StrongLocal,
        };
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken);

        Assert.NotNull(result.Proposal);
        Assert.Equal("two", result.Proposal!.Files.Single().ProposedText);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Equal(ReasoningMode.FastLocal, provider.Requests[0].PreferredMode);
        Assert.Equal(ReasoningMode.StrongLocal, provider.Requests[1].PreferredMode);
        Assert.Contains("Предыдущий structured project-chat ответ", provider.Requests[1].Prompt, StringComparison.Ordinal);
        Assert.True(provider.Requests[0].CloudFallbackAllowed);
        Assert.False(provider.Requests[1].CloudFallbackAllowed);
        Assert.Equal(provider.Requests[0].StablePromptPrefixLength, provider.Requests[1].StablePromptPrefixLength);
        Assert.Equal(
            provider.Requests[0].Prompt[..provider.Requests[0].StablePromptPrefixLength!.Value],
            provider.Requests[1].Prompt[..provider.Requests[1].StablePromptPrefixLength!.Value]);
    }

    [Fact]
    public async Task InvalidExternalOutputDoesNotGetHiddenCostRetry()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), "one", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider("not json", usedExternal: true);
        var service = Fixture.Service(provider);

        await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken));

        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task ExactOperationsRequireValidOccurrencesAndNeverWriteOnMismatch()
    {
        using var fixture = new Fixture();
        const string original = "alpha beta alpha";
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), original, TestContext.Current.CancellationToken);
        var ambiguous = Fixture.Service(new FakeReasoningProvider(ModelResponse("bad", true, "notes.txt", Operation("alpha", "gamma")), usedExternal: false));
        var error = await Assert.ThrowsAsync<ArtasException>(() => ambiguous.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken));
        Assert.Contains("ровно один раз", error.UserMessage, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Path("notes.txt"), TestContext.Current.CancellationToken));

        var missing = Fixture.Service(new FakeReasoningProvider(ModelResponse("bad", true, "notes.txt", Operation("missing", "gamma", all: true)), usedExternal: false));
        await Assert.ThrowsAsync<ArtasException>(() => missing.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken));
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Path("notes.txt"), TestContext.Current.CancellationToken));

        var replaceAll = Fixture.Service(new FakeReasoningProvider(ModelResponse("ok", true, "notes.txt", Operation("alpha", "gamma", all: true)), usedExternal: false));
        var result = await replaceAll.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken);
        Assert.Equal("gamma beta gamma", result.Proposal!.Files.Single().ProposedText);
    }

    [Fact]
    public async Task ExternalEditsPreserveLocalOriginalContentEvenWhenContextWasRedactedOrMinimized()
    {
        using var fixture = new Fixture();
        const string original = "const string Secret = \"sk-secret\";\nconst int Value = 1;\n";
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), original, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(
            ModelResponse("answer", true, "Demo.cs", Operation("const int Value = 1;", "const int Value = 2;")),
            usedExternal: true,
            privacyRedactions: 1,
            privacyMinimized: true);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("Demo.cs")], TestContext.Current.CancellationToken);

        Assert.NotNull(result.Proposal);
        Assert.Equal(1, result.PrivacyRedactions);
        Assert.True(result.PrivacyMinimized);
        Assert.Contains("sk-secret", result.Proposal!.Files.Single().ProposedText, StringComparison.Ordinal);
        Assert.Contains("Value = 2", result.Proposal.Files.Single().ProposedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LargeFilesCanBeEditedThroughExactSelectionOperations()
    {
        using var fixture = new Fixture();
        var markerAt = 12000;
        var large = new string('x', markerAt) + "UNIQUE_MARKER" + new string('x', 12000);
        await File.WriteAllTextAsync(fixture.Path("large.txt"), large, TestContext.Current.CancellationToken);
        var selectionStart = markerAt - 10;
        var selectionEnd = markerAt + 30;
        var discussProvider = new FakeReasoningProvider(ModelResponse("Большой файл можно обсуждать по выделению.", false, string.Empty), usedExternal: false);
        var discussService = Fixture.Service(discussProvider);
        var discussion = await discussService.SendAsync(fixture.Root, "что в выделении?", [new ProjectChatAttachment("large.txt", selectionStart, selectionEnd)], TestContext.Current.CancellationToken);
        Assert.Null(discussion.Proposal);
        Assert.Contains("full_file_included=\"false\"", discussProvider.Requests.Single().Prompt, StringComparison.Ordinal);
        Assert.Contains("<file_excerpt", discussProvider.Requests.Single().Prompt, StringComparison.Ordinal);
        Assert.Contains("<user_selection>", discussProvider.Requests.Single().Prompt, StringComparison.Ordinal);

        var editingProvider = new FakeReasoningProvider(ModelResponse("ok", true, "large.txt", Operation("UNIQUE_MARKER", "CHANGED_MARKER")), usedExternal: false);
        var editingService = Fixture.Service(editingProvider);
        var result = await editingService.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("large.txt", selectionStart, selectionEnd)], TestContext.Current.CancellationToken);
        Assert.NotNull(result.Proposal);
        Assert.Contains("CHANGED_MARKER", result.Proposal!.Files.Single().ProposedText, StringComparison.Ordinal);
        Assert.Equal(large.Length + 1, result.Proposal.Files.Single().ProposedText.Length);
    }

    [Fact]
    public async Task PartialLargeFileEditsRejectFragmentsOutsideShownExcerptsEvenWhenTheyExist()
    {
        using var fixture = new Fixture();
        var selectionStart = 12000;
        var large = "HIDDEN_MARKER" + new string('x', selectionStart - "HIDDEN_MARKER".Length) + "VISIBLE_MARKER" + new string('x', 12000);
        await File.WriteAllTextAsync(fixture.Path("large.txt"), large, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("bad", true, "large.txt", Operation("HIDDEN_MARKER", "CHANGED")), usedExternal: false);
        var service = Fixture.Service(provider);

        var error = await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("large.txt", selectionStart - 10, selectionStart + 30)], TestContext.Current.CancellationToken));

        Assert.Contains("вне показанного file_excerpt/selection", error.UserMessage, StringComparison.Ordinal);
        Assert.All(provider.Requests, request => Assert.DoesNotContain("HIDDEN_MARKER", request.Prompt, StringComparison.Ordinal));
        Assert.Equal(large, await File.ReadAllTextAsync(fixture.Path("large.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExactOperationsCannotExpandFileBeyondEditableWorkspaceLimit()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), new string('a', 59950), TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("ok", true, "notes.txt", Operation("aaa", new string('b', 100))), usedExternal: false);
        var service = Fixture.Service(provider);

        var ex = await Assert.ThrowsAsync<ArtasException>(() => service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken));

        Assert.Equal(ArtasErrorCode.InvalidInput, ex.Code);
    }

    [Fact]
    public async Task ExactOperationsAdaptLfModelOutputToCrlfDocumentsWithoutChangingLineEndings()
    {
        using var fixture = new Fixture();
        const string original = "one\r\ntwo\r\n";
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), original, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("ok", true, "notes.txt", Operation("one\ntwo", "one\nTWO")), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "edit", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken);

        Assert.Equal("one\r\nTWO\r\n", result.Proposal!.Files.Single().ProposedText);
    }

    [Fact]
    public async Task FullContextBudgetReservesSelectionsBeforeFullFiles()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("first.txt"), new string('a', 4500), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("second.txt"), new string('b', 4500), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(fixture.Path("small.txt"), "small", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(
            fixture.Root,
            "объясни выделение",
            [
                new ProjectChatAttachment("first.txt", 0, 4000),
                new ProjectChatAttachment("second.txt", 0, 4000),
                new ProjectChatAttachment("small.txt"),
            ],
            TestContext.Current.CancellationToken);

        Assert.Null(result.Proposal);
        var prompt = provider.Requests.Single().Prompt;
        Assert.Equal(2, CountOccurrences(prompt, "<user_selection>"));
        var smallAttachment = prompt.IndexOf("<attached_file path=\"small.txt\"", StringComparison.Ordinal);
        Assert.True(smallAttachment >= 0);
        Assert.Contains("[full file omitted", prompt[smallAttachment..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task LargeFileWithoutSelectionUsesBoundedRelevantExcerptsInsteadOfWholeFile()
    {
        using var fixture = new Fixture();
        var filler = string.Concat(Enumerable.Range(0, 180).Select(index => "public static int Helper" + index + "() => " + index + ";\n"));
        var original = "namespace Demo;\n\npublic static class Demo\n{\n    " + filler + "    public static int Value() => 1;\n}\n";
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), original, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);

        await service.SendAsync(fixture.Root, "объясни метод Value", [new ProjectChatAttachment("Demo.cs")], TestContext.Current.CancellationToken);

        var prompt = provider.Requests.Single().Prompt;
        Assert.Contains("full_file_included=\"false\"", prompt, StringComparison.Ordinal);
        Assert.Contains("<file_excerpt", prompt, StringComparison.Ordinal);
        Assert.Contains("public static int Value() => 1;", prompt, StringComparison.Ordinal);
        Assert.True(CountOccurrences(prompt, "Helper") < CountOccurrences(original, "Helper") / 2);
    }

    [Fact]
    public async Task LargeFileRetrievalMatchesCamelCaseIdentifierParts()
    {
        using var fixture = new Fixture();
        var filler = string.Concat(Enumerable.Range(0, 180).Select(index => "public static int Helper" + index + "() => " + index + ";\n"));
        var original = "namespace Demo;\n\npublic static class Demo\n{\n    " + filler + "    public sealed class ProjectChatService {}\n}\n";
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), original, TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);

        await service.SendAsync(fixture.Root, "объясни chat service", [new ProjectChatAttachment("Demo.cs")], TestContext.Current.CancellationToken);

        Assert.Contains("ProjectChatService", provider.Requests.Single().Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PromptPlacesVariableUserMessageAfterStableFileContextForPrefixCacheReuse()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), "public static int Value() => 1;\n", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);

        await service.SendAsync(fixture.Root, "объясни Value", [new ProjectChatAttachment("Demo.cs")], TestContext.Current.CancellationToken);

        var request = provider.Requests.Single();
        var prompt = request.Prompt;
        var markerIndex = prompt.IndexOf("\n\nЗапрос пользователя:", StringComparison.Ordinal);
        Assert.True(markerIndex > prompt.IndexOf("</attached_file>", StringComparison.Ordinal));
        Assert.Equal(markerIndex, request.StablePromptPrefixLength);
        Assert.False(char.IsHighSurrogate(prompt[markerIndex - 1]));
    }

    [Fact]
    public async Task MemoryOnlyConversationKeepsBoundedHistoryAndExtendsStablePromptPrefix()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), "public static int Value() => 1;\n", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);
        var attachments = new[] { new ProjectChatAttachment("Demo.cs") };

        var first = await service.SendAsync(fixture.Root, "что делает Value?", attachments, TestContext.Current.CancellationToken);
        var second = await service.SendAsync(fixture.Root, "объясни подробнее", attachments, TestContext.Current.CancellationToken, first.ConversationId);

        Assert.Equal(first.ConversationId, second.ConversationId);
        Assert.False(string.IsNullOrWhiteSpace(first.ConversationId));
        var requests = provider.Requests;
        Assert.Equal(2, requests.Count);
        Assert.DoesNotContain("<project_chat_history", requests[0].Prompt, StringComparison.Ordinal);
        Assert.Contains("<project_chat_history memory_only=\"true\" older_messages_omitted=\"0\">", requests[1].Prompt, StringComparison.Ordinal);
        Assert.Contains("что делает Value?", requests[1].Prompt, StringComparison.Ordinal);
        Assert.Contains("Нет правки.", requests[1].Prompt, StringComparison.Ordinal);
        Assert.True(requests[1].Prompt.IndexOf("</project_chat_history>", StringComparison.Ordinal) < requests[1].Prompt.IndexOf("Запрос пользователя:", StringComparison.Ordinal));
        var firstPrefix = requests[0].Prompt[..requests[0].StablePromptPrefixLength!.Value];
        var secondPrefix = requests[1].Prompt[..requests[1].StablePromptPrefixLength!.Value];
        Assert.StartsWith(firstPrefix, secondPrefix, StringComparison.Ordinal);

        var list = await service.ListConversationsAsync(fixture.Root, TestContext.Current.CancellationToken);
        var info = Assert.Single(list);
        Assert.Equal(first.ConversationId, info.Id);
        Assert.True(info.MemoryOnly);
        Assert.Equal(4, info.MessageCount);
        var snapshot = await service.GetConversationAsync(fixture.Root, first.ConversationId, TestContext.Current.CancellationToken);
        Assert.Equal(["user", "assistant", "user", "assistant"], snapshot.Messages.Select(message => message.Role).ToArray());
        Assert.Equal("Demo.cs", snapshot.Messages[0].Attachments.Single().RelativePath);
        Assert.True(snapshot.MemoryOnly);

        Assert.True(await service.RenameConversationAsync(fixture.Root, first.ConversationId, "Разбор Demo", TestContext.Current.CancellationToken));
        Assert.Equal("Разбор Demo", (await service.GetConversationAsync(fixture.Root, first.ConversationId, TestContext.Current.CancellationToken)).Title);
        Assert.True(service.DeleteConversation(fixture.Root, first.ConversationId));
        Assert.Empty(await service.ListConversationsAsync(fixture.Root, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArtasException>(() => service.GetConversationAsync(fixture.Root, first.ConversationId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConversationHistoryIsPrivacySensitiveEvenWithoutCurrentAttachments()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);

        var first = await service.SendAsync(fixture.Root, "первый вопрос", [], TestContext.Current.CancellationToken);
        await service.SendAsync(fixture.Root, "второй вопрос", [], TestContext.Current.CancellationToken, first.ConversationId);

        Assert.False(provider.Requests[0].PrivacySensitive);
        Assert.False(provider.Requests[0].ContainsMemoryContext);
        Assert.True(provider.Requests[1].PrivacySensitive);
        Assert.True(provider.Requests[1].ContainsMemoryContext);
    }

    [Fact]
    public async Task DeletingConversationAlsoDiscardsItsUnappliedProposalMemory()
    {
        using var fixture = new Fixture();
        const string original = "one\n";
        await File.WriteAllTextAsync(fixture.Path("notes.txt"), original, TestContext.Current.CancellationToken);
        var service = Fixture.Service(new FakeReasoningProvider(ModelResponse("edit", true, "notes.txt", Operation("one\n", "two\n")), usedExternal: false));

        var result = await service.SendAsync(fixture.Root, "change it", [new ProjectChatAttachment("notes.txt")], TestContext.Current.CancellationToken);

        Assert.NotNull(result.Proposal);
        Assert.Equal(result.ConversationId, result.Proposal!.ConversationId);
        Assert.True(service.DeleteConversation(fixture.Root, result.ConversationId));
        Assert.False(service.DiscardProposal(fixture.Root, result.Proposal.Id));
        await Assert.ThrowsAsync<ArtasException>(() => service.ApplyProposalAsync(fixture.Root, result.Proposal.Id, TestContext.Current.CancellationToken));
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Path("notes.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OptedInPersistentConversationsSurviveServiceRestartAndDeletionIsPersisted()
    {
        using var fixture = new Fixture();
        var storePath = fixture.Path("project_chat_conversations.json");
        await File.WriteAllTextAsync(fixture.Path("Demo.cs"), "public static int Value() => 1;\n", TestContext.Current.CancellationToken);
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.\nВторая строка.", true, "Demo.cs", Operation("=> 1", "=> 2")), usedExternal: false);
        var firstService = new ProjectChatService(new WorkspaceService(new SafeTextFileStore()), provider, new JsonProjectChatConversationStore(storePath));

        var result = await firstService.SendAsync(fixture.Root, "первый\nвопрос", [new ProjectChatAttachment("Demo.cs", 2, 8)], TestContext.Current.CancellationToken);

        var storage = firstService.GetStorageState();
        Assert.True(storage.Configured);
        Assert.True(storage.Active);
        Assert.False(storage.MemoryOnly);
        Assert.True(File.Exists(storePath));

        var restarted = new ProjectChatService(new WorkspaceService(new SafeTextFileStore()), provider, new JsonProjectChatConversationStore(storePath));
        var list = await restarted.ListConversationsAsync(fixture.Root, TestContext.Current.CancellationToken);
        var info = Assert.Single(list);
        Assert.False(info.MemoryOnly);
        var snapshot = await restarted.GetConversationAsync(fixture.Root, result.ConversationId, TestContext.Current.CancellationToken);
        Assert.False(snapshot.MemoryOnly);
        Assert.Equal("первый\nвопрос", snapshot.Messages[0].Text);
        Assert.Equal("Нет правки.\nВторая строка.", snapshot.Messages[1].Text);
        Assert.Equal("Demo.cs", snapshot.Messages[0].Attachments.Single().RelativePath);
        Assert.NotNull(result.Proposal);
        Assert.Null(snapshot.Messages[1].ProposalId);

        Assert.True(restarted.DeleteConversation(fixture.Root, result.ConversationId));
        var afterDelete = new ProjectChatService(new WorkspaceService(new SafeTextFileStore()), provider, new JsonProjectChatConversationStore(storePath));
        Assert.Empty(await afterDelete.ListConversationsAsync(fixture.Root, TestContext.Current.CancellationToken));
    }


    [Fact]
    public async Task PersistentDeleteRollsBackInMemoryWhenDurableSnapshotCannotBeWritten()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = new ProjectChatService(new WorkspaceService(new SafeTextFileStore()), provider, new FailingConversationStore());

        var result = await service.SendAsync(fixture.Root, "вопрос", [], TestContext.Current.CancellationToken);
        Assert.False(service.GetStorageState().Active);

        Assert.False(service.DeleteConversation(fixture.Root, result.ConversationId));

        var snapshot = await service.GetConversationAsync(fixture.Root, result.ConversationId, TestContext.Current.CancellationToken);
        Assert.Equal(2, snapshot.Messages.Count);
    }

    [Fact]
    public async Task ConversationMessagesAreBoundedAndOmissionIsTruthful()
    {
        using var fixture = new Fixture();
        var provider = new FakeReasoningProvider(ModelResponse("Нет правки.", false, string.Empty), usedExternal: false);
        var service = Fixture.Service(provider);

        var result = await service.SendAsync(fixture.Root, "вопрос 1", [], TestContext.Current.CancellationToken);
        for (var index = 2; index <= 16; index++)
        {
            result = await service.SendAsync(fixture.Root, "вопрос " + index, [], TestContext.Current.CancellationToken, result.ConversationId);
        }

        var snapshot = await service.GetConversationAsync(fixture.Root, result.ConversationId, TestContext.Current.CancellationToken);
        Assert.Equal(ProjectChatLimits.MaxConversationMessages, snapshot.Messages.Count);
        Assert.Equal(2, snapshot.OmittedOlderMessages);
    }

    private static int CountOccurrences(string text, string fragment)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(fragment, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += fragment.Length;
        }

        return count;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static object Operation(string find, string replace, bool all = false) => new { find, replace, all };

    private static string ModelResponse(string answer, bool present, string path, params object[] operations)
    {
        if (present != (operations.Length != 0))
        {
            throw new InvalidOperationException("Inconsistent test model response.");
        }

        return JsonSerializer.Serialize(new
        {
            answer,
            changes = present ? [new { path, edits = operations }] : Array.Empty<object>(),
            created_files = Array.Empty<object>(),
        });
    }

    private static string MultiFileModelResponse(string answer, params object[] changes) => PatchModelResponse(answer, changes, []);

    private static string PatchModelResponse(string answer, object[] changes, object[] createdFiles) => JsonSerializer.Serialize(new { answer, changes, created_files = createdFiles });

    private static object FileChange(string path, params object[] operations) => new { path, edits = operations };

    private static object CreatedFile(string path, string content) => new { path, content };

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("artas-project-chat-");
        public TrustedRoot Root { get; }

        public Fixture()
        {
            Root = TrustedRoot.Create(directory.FullName);
        }

        public string Path(string name) => System.IO.Path.Combine(directory.FullName, name);

        public static ProjectChatService Service(FakeReasoningProvider provider) => new(new WorkspaceService(new SafeTextFileStore()), provider);

        public void Dispose() => directory.Delete(true);
    }

    private sealed class ThrowOnCreateWorkspace(IWorkspaceService inner, string failingPath) : IWorkspaceService
    {
        public WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken) => inner.Scan(root, cancellationToken);

        public Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.OpenAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveWithoutAdditionalBackupAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPath(root, relativePath);

        public WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPlan(root, relativePath);

        public Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.CreateDirectoryAsync(root, relativePath, cancellationToken);

        public Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.DeleteDirectoryIfEmptyAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken) =>
            string.Equals(relativePath, failingPath, StringComparison.Ordinal)
                ? throw new IOException("simulated pre-create failure")
                : inner.CreateAsync(root, relativePath, text, cancellationToken);

        public Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.DeleteIfUnchangedAsync(root, relativePath, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
    }

    private sealed class ThrowAfterSuccessfulSaveWorkspace(IWorkspaceService inner) : IWorkspaceService
    {
        public WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken) => inner.Scan(root, cancellationToken);

        public Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.OpenAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public async Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken)
        {
            _ = await inner.SaveWithoutAdditionalBackupAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
            throw new IOException("simulated post-write result failure");
        }

        public string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPath(root, relativePath);

        public WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPlan(root, relativePath);

        public Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.CreateDirectoryAsync(root, relativePath, cancellationToken);

        public Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.DeleteDirectoryIfEmptyAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken) => inner.CreateAsync(root, relativePath, text, cancellationToken);

        public Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.DeleteIfUnchangedAsync(root, relativePath, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
    }

    private sealed class TamperAndConflictOnCreateWorkspace(IWorkspaceService inner, string conflictPath, string tamperPath) : IWorkspaceService
    {
        public WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken) => inner.Scan(root, cancellationToken);

        public Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.OpenAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveWithoutAdditionalBackupAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPath(root, relativePath);

        public WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPlan(root, relativePath);

        public Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.CreateDirectoryAsync(root, relativePath, cancellationToken);

        public Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.DeleteDirectoryIfEmptyAsync(root, relativePath, cancellationToken);

        public async Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken)
        {
            if (string.Equals(relativePath, conflictPath, StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(System.IO.Path.Combine(root.FullPath, tamperPath), "external-edit", cancellationToken);
                await File.WriteAllTextAsync(System.IO.Path.Combine(root.FullPath, conflictPath), "external", cancellationToken);
            }

            return await inner.CreateAsync(root, relativePath, text, cancellationToken);
        }

        public Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.DeleteIfUnchangedAsync(root, relativePath, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
    }

    private sealed class ConflictOnCreateWorkspace(IWorkspaceService inner, string conflictPath, string replacement) : IWorkspaceService
    {
        public WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken) => inner.Scan(root, cancellationToken);

        public Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.OpenAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.SaveWithoutAdditionalBackupAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPath(root, relativePath);

        public WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPlan(root, relativePath);

        public Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.CreateDirectoryAsync(root, relativePath, cancellationToken);

        public Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.DeleteDirectoryIfEmptyAsync(root, relativePath, cancellationToken);

        public async Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken)
        {
            if (string.Equals(relativePath, conflictPath, StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(System.IO.Path.Combine(root.FullPath, relativePath), replacement, cancellationToken);
            }

            return await inner.CreateAsync(root, relativePath, text, cancellationToken);
        }

        public Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.DeleteIfUnchangedAsync(root, relativePath, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
    }

    private sealed class ConflictOnSaveWorkspace(IWorkspaceService inner, string conflictPath, string replacement) : IWorkspaceService
    {
        public WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken) => inner.Scan(root, cancellationToken);

        public Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.OpenAsync(root, relativePath, cancellationToken);

        public string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPath(root, relativePath);

        public WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath) => inner.ValidateCreatableDocumentPlan(root, relativePath);

        public Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.CreateDirectoryAsync(root, relativePath, cancellationToken);

        public Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken) => inner.DeleteDirectoryIfEmptyAsync(root, relativePath, cancellationToken);

        public Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken) => inner.CreateAsync(root, relativePath, text, cancellationToken);

        public Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken) =>
            inner.DeleteIfUnchangedAsync(root, relativePath, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);

        public async Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken)
        {
            await ConflictAsync(root, relativePath, cancellationToken);
            return await inner.SaveAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
        }

        public async Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken)
        {
            await ConflictAsync(root, relativePath, cancellationToken);
            return await inner.SaveWithoutAdditionalBackupAsync(root, relativePath, editedText, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint, cancellationToken);
        }

        private async Task ConflictAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken)
        {
            if (string.Equals(relativePath, conflictPath, StringComparison.Ordinal))
            {
                await File.WriteAllTextAsync(System.IO.Path.Combine(root.FullPath, relativePath), replacement, cancellationToken);
            }
        }
    }

    private sealed class FailingConversationStore : IProjectChatConversationStore
    {
        public ProjectChatConversationStoreLoadResult Load() => new([], false, string.Empty);

        public bool TrySave(IReadOnlyList<ProjectChatStoredConversation> conversations, out string diagnostic)
        {
            diagnostic = "simulated write failure";
            return false;
        }
    }

    private sealed class FakeReasoningProvider(string responseText, bool usedExternal, int privacyRedactions = 0, bool privacyMinimized = false) : ILocalReasoningProvider
    {
        private int _completed;
        public List<ReasoningRequest> Requests { get; } = [];
        public string? SecondResponseText { get; init; }
        public ReasoningMode? InitialActualMode { get; init; }
        public ReasoningMode? SecondActualMode { get; init; }
        public ReasoningMode Mode => ReasoningMode.FastLocal;

        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var useSecond = _completed++ > 0 && SecondResponseText is not null;
            var actualMode = useSecond && SecondActualMode is { } secondMode
                ? secondMode
                : InitialActualMode ?? (usedExternal ? ReasoningMode.Api : ReasoningMode.FastLocal);
            return Task.FromResult(new ReasoningResponse(
                useSecond ? SecondResponseText! : responseText,
                actualMode,
                actualMode == ReasoningMode.StrongLocal ? "fake-strong-local" : usedExternal ? "fake-external" : "fake-local",
                usedExternal && actualMode == ReasoningMode.Api,
                TotalTokens: 10,
                PrivacyRedactions: privacyRedactions,
                PrivacyMinimized: privacyMinimized));
        }
    }
}
