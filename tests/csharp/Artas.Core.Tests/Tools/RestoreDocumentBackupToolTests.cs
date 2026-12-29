using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class RestoreDocumentBackupToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-restore-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;

    public RestoreDocumentBackupToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
    }

    [Fact]
    public async Task RestoreRecoversBackupAndPreservesCurrentStateForRollback()
    {
        var store = new SafeTextFileStore();
        await store.WriteAtomicallyAsync(_root, "notes.txt", "original", 1024, null, null, false, CancellationToken.None);
        var originalSnapshot = await store.ReadAsync(_root, "notes.txt", 1024, CancellationToken.None);
        await store.WriteAtomicallyAsync(_root, "notes.txt", "changed", 1024, originalSnapshot.Length, originalSnapshot.LastWriteTimeUtc, true, CancellationToken.None);
        var action = new RestoreDocumentBackupToolAction();

        var validation = await action.ValidateAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolValidationStatus.RequiresConfirmation, validation.Status);
        var restored = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, restored.Status);
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt")));

        var rollback = await action.ExecuteAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, rollback.Status);
        Assert.Equal("changed", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt")));
    }

    [Fact]
    public async Task TamperedBackupIsRejectedByHashVerification()
    {
        var store = new SafeTextFileStore();
        await store.WriteAtomicallyAsync(_root, "notes.txt", "original", 1024, null, null, false, CancellationToken.None);
        var originalSnapshot = await store.ReadAsync(_root, "notes.txt", 1024, CancellationToken.None);
        await store.WriteAtomicallyAsync(_root, "notes.txt", "changed", 1024, originalSnapshot.Length, originalSnapshot.LastWriteTimeUtc, true, CancellationToken.None);
        var backup = Directory.GetFiles(Path.Combine(_rootPath, ".artas", "backups"), "*.bak").Single();
        await File.WriteAllTextAsync(backup, "tampered");

        var validation = await new RestoreDocumentBackupToolAction().ValidateAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
        Assert.Equal("changed", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt")));
    }

    [Fact]
    public async Task CorruptIndexFailsClosedAndIsNotOverwritten()
    {
        var backupDirectory = Path.Combine(_rootPath, ".artas", "backups");
        Directory.CreateDirectory(backupDirectory);
        var index = Path.Combine(backupDirectory, "backups.json");
        await File.WriteAllTextAsync(index, "not json");
        var store = new SafeTextFileStore();
        await store.WriteAtomicallyAsync(_root, "notes.txt", "original", 1024, null, null, false, CancellationToken.None);
        var snapshot = await store.ReadAsync(_root, "notes.txt", 1024, CancellationToken.None);

        await Assert.ThrowsAsync<Artas.Core.Errors.ArtasException>(() => store.WriteAtomicallyAsync(_root, "notes.txt", "changed", 1024, snapshot.Length, snapshot.LastWriteTimeUtc, true, CancellationToken.None));

        Assert.Equal("not json", await File.ReadAllTextAsync(index));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt")));
    }


    [Fact]
    public async Task SymlinkBackupDirectoryIsNotUsedAsEscape()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var outside = Path.Combine(_rootPath, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.Combine(_rootPath, ".artas"));
        Directory.CreateSymbolicLink(Path.Combine(_rootPath, ".artas", "backups"), outside);
        var store = new SafeTextFileStore();
        await store.WriteAtomicallyAsync(_root, "notes.txt", "original", 1024, null, null, false, CancellationToken.None);
        var snapshot = await store.ReadAsync(_root, "notes.txt", 1024, CancellationToken.None);

        await Assert.ThrowsAsync<Artas.Core.Errors.ArtasException>(() => store.WriteAtomicallyAsync(_root, "notes.txt", "changed", 1024, snapshot.Length, snapshot.LastWriteTimeUtc, true, CancellationToken.None));

        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt")));
    }

    private ToolExecutionRequest Request() =>
        new(new FastIntent("restore_document_backup", new Dictionary<string, object?> { ["path"] = "notes.txt" }, .95), _root, null);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_rootPath, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
