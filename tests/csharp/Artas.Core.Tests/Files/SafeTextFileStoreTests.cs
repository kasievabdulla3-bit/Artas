using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Infrastructure.Files;
using Xunit;

namespace Artas.Core.Tests.Files;

public sealed class SafeTextFileStoreTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-store-tests-" + Guid.NewGuid().ToString("N"));

    public SafeTextFileStoreTests() => Directory.CreateDirectory(_rootPath);

    [Fact]
    public async Task WriteAndRead_RoundTripsUtf8Text()
    {
        var root = TrustedRoot.Create(_rootPath);
        var store = new SafeTextFileStore();

        var written = await store.WriteAtomicallyAsync(root, "notes/hello.txt", "privet — Артас", 1024 * 1024, null, null, true, CancellationToken.None);
        var read = await store.ReadAsync(root, "notes/hello.txt", 1024 * 1024, CancellationToken.None);

        Assert.Equal("privet — Артас", read.Text);
        Assert.Equal(read.Length, written.Length);
    }

    [Fact]
    public async Task WriteAtomically_RejectsChangedExpectedVersion()
    {
        var root = TrustedRoot.Create(_rootPath);
        var store = new SafeTextFileStore();
        var original = await store.WriteAtomicallyAsync(root, "file.txt", "one", 1024, null, null, true, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "file.txt"), "external");

        var ex = await Assert.ThrowsAsync<ArtasException>(() => store.WriteAtomicallyAsync(
            root,
            "file.txt",
            "two",
            1024,
            original.Length,
            original.LastWriteTimeUtc,
            true,
            CancellationToken.None));

        Assert.Equal(ArtasErrorCode.FileConflict, ex.Code);
    }

    [Fact]
    public async Task WriteAtomically_PreservesUnixExecuteBits()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = TrustedRoot.Create(_rootPath);
        var store = new SafeTextFileStore();
        var original = await store.WriteAtomicallyAsync(root, "script.sh", "echo one", 1024, null, null, false, CancellationToken.None);
        var fullPath = Path.Combine(_rootPath, "script.sh");
        File.SetUnixFileMode(fullPath, File.GetUnixFileMode(fullPath) | UnixFileMode.UserExecute);

        await store.WriteAtomicallyAsync(root, "script.sh", "echo two", 1024, original.Length, original.LastWriteTimeUtc, true, CancellationToken.None);

        Assert.True((File.GetUnixFileMode(fullPath) & UnixFileMode.UserExecute) != 0);
    }

    [Fact]
    public async Task WriteAtomically_CreatesBackupBeforeOverwrite()
    {
        var root = TrustedRoot.Create(_rootPath);
        var store = new SafeTextFileStore();
        var original = await store.WriteAtomicallyAsync(root, "file.txt", "one", 1024, null, null, false, CancellationToken.None);

        await store.WriteAtomicallyAsync(root, "file.txt", "two", 1024, original.Length, original.LastWriteTimeUtc, true, CancellationToken.None);

        var backupDirectory = Path.Combine(_rootPath, ".artas", "backups");
        Assert.True(Directory.Exists(backupDirectory));
        Assert.NotEmpty(Directory.GetFiles(backupDirectory));
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
