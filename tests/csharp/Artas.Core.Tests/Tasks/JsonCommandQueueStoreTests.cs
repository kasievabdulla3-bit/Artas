using Artas.Core.Tasks;
using Artas.Infrastructure.Tasks;

namespace Artas.Core.Tests.Tasks;

public sealed class JsonCommandQueueStoreTests
{
    [Fact]
    public void Store_RoundTripsBoundedFifoQueueWithOwnerOnlyFile()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "command_queue.json");
            var store = new JsonCommandQueueStore(path);
            var first = new PersistedQueuedCommand(Guid.NewGuid(), "создай папку alpha", directory, DateTimeOffset.UtcNow);
            var second = new PersistedQueuedCommand(Guid.NewGuid(), "который час", string.Empty, DateTimeOffset.UtcNow.AddSeconds(1));

            Assert.True(store.TrySave([first, second], out var error));
            Assert.Null(error);
            var restored = store.Load(out var loadError);

            Assert.Null(loadError);
            Assert.Equal([first, second], restored);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_RejectsUnsaveableCommandsWithoutWritingQueue()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "command_queue.json");
            var store = new JsonCommandQueueStore(path);
            var commands = Enumerable.Range(0, 11)
                .Select(index => new PersistedQueuedCommand(Guid.NewGuid(), "command " + index, string.Empty, DateTimeOffset.UtcNow))
                .ToArray();

            Assert.False(store.TrySave(commands, out var error));
            Assert.Contains("лимит", error);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }


    [Fact]
    public void Store_RefusesToPersistSecretShapedCommandText()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "command_queue.json");
            var store = new JsonCommandQueueStore(path);
            var command = new PersistedQueuedCommand(Guid.NewGuid(), "use key sk-2222222222bbbbbbbbbbbbbbbb in this command", string.Empty, DateTimeOffset.UtcNow);

            Assert.False(store.TrySave([command], out var error));

            Assert.Contains("секрет", error);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_QuarantinesCorruptQueueAndDoesNotRestoreIt()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "command_queue.json");
            File.WriteAllText(path, "{\"schema_version\":1,\"payload\":{\"commands\":[]},\"integrity\":{\"algorithm\":\"sha256\",\"hash\":\"bad\"}}");
            var store = new JsonCommandQueueStore(path);

            var restored = store.Load(out var error);

            Assert.Empty(restored);
            Assert.Contains("целостности", error);
            Assert.False(File.Exists(path));
            Assert.True(File.Exists(path + ".corrupt-backup"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_ClearRemovesPersistedQueue()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "command_queue.json");
            var store = new JsonCommandQueueStore(path);
            Assert.True(store.TrySave([new PersistedQueuedCommand(Guid.NewGuid(), "который час", string.Empty, DateTimeOffset.UtcNow)], out _));
            Assert.True(File.Exists(path));

            Assert.True(store.TryClear(out var error));

            Assert.Null(error);
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-command-queue-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
