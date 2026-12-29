using System.Diagnostics;
using System.Text.Json;
using Artas.Execution.Reasoning;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class LlamaServerOwnershipTests
{
    private static readonly string PowerShellPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "System32",
        "WindowsPowerShell",
        "v1.0",
        "powershell.exe");

    [Fact]
    public void TrackWritesExactMetadataAndUntrackDeletesIt()
    {
        var directory = CreateTempDirectory();
        using var process = StartSleep();
        try
        {
            var store = new LlamaServerOwnershipStore(directory);
            Assert.True(store.TryTrack("strong", process, PowerShellPath, 8091, out var error), error);
            var path = Path.Combine(store.DirectoryPath, store.InstanceId + ".strong.json");
            Assert.True(File.Exists(path));
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var names = document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(
                ["instance_id", "launched_at_utc", "owner_process_id", "owner_process_start_time_utc_ticks", "port", "process_id", "process_start_time_utc_ticks", "schema_version", "server_executable", "slot"],
                names);
            Assert.Equal(process.Id, document.RootElement.GetProperty("process_id").GetInt32());
            Assert.Equal(8091, document.RootElement.GetProperty("port").GetInt32());
            Assert.DoesNotContain("api", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);

            store.Untrack("strong");
            Assert.False(File.Exists(path));
        }
        finally
        {
            KillQuietly(process);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void WindowsReconciliationStopsVerifiedOrphanButNotLiveManagedProcess()
    {
        var directory = CreateTempDirectory();
        using var orphan = StartSleep();
        using var child = StartSleep();
        try
        {
            var store = new LlamaServerOwnershipStore(directory);
            Directory.CreateDirectory(store.DirectoryPath);
            var deadOwner = StartAndStopOwner();
            WriteManualEntry(store.DirectoryPath, "orphaned.strong.json", orphan, ExecutablePath(orphan), deadOwner.Pid, deadOwner.StartTicks);
            using var currentProcess = Process.GetCurrentProcess();
            WriteManualEntry(store.DirectoryPath, "managed.strong.json", child, ExecutablePath(child), Environment.ProcessId, currentProcess.StartTime.ToUniversalTime().Ticks);

            var result = store.ReconcileOrphanedServers();

            Assert.Equal(1, result.OrphanedServersStopped);
            Assert.False(ProcessExists(orphan.Id));
            Assert.True(ProcessExists(child.Id));
            Assert.False(File.Exists(Path.Combine(store.DirectoryPath, "orphaned.strong.json")));
            Assert.True(File.Exists(Path.Combine(store.DirectoryPath, "managed.strong.json")));
        }
        finally
        {
            KillQuietly(orphan);
            KillQuietly(child);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void WindowsReconciliationDoesNotKillExecutableOrStartTimeMismatch()
    {
        var directory = CreateTempDirectory();
        using var process = StartSleep();
        try
        {
            var store = new LlamaServerOwnershipStore(directory);
            Directory.CreateDirectory(store.DirectoryPath);
            var deadOwner = StartAndStopOwner();
            var cmdPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "cmd.exe");
            WriteManualEntry(store.DirectoryPath, "mismatch.strong.json", process, cmdPath, deadOwner.Pid, deadOwner.StartTicks);

            var result = store.ReconcileOrphanedServers();

            Assert.Equal(0, result.OrphanedServersStopped);
            Assert.Equal(1, result.StaleEntriesRemoved);
            Assert.True(ProcessExists(process.Id));
            Assert.False(File.Exists(Path.Combine(store.DirectoryPath, "mismatch.strong.json")));
        }
        finally
        {
            KillQuietly(process);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CorruptOwnershipMetadataIsQuarantinedWithoutProcessAction()
    {
        var directory = CreateTempDirectory();
        try
        {
            var store = new LlamaServerOwnershipStore(directory);
            Directory.CreateDirectory(store.DirectoryPath);
            var path = Path.Combine(store.DirectoryPath, "corrupt.strong.json");
            File.WriteAllText(path, "{not-json");

            var result = store.ReconcileOrphanedServers();

            Assert.Equal(1, result.CorruptEntriesQuarantined);
            Assert.False(File.Exists(path));
            Assert.Single(Directory.GetFiles(store.DirectoryPath, "corrupt.strong.json.corrupt.*"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-ownership-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static Process StartSleep()
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = PowerShellPath,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        process.StartInfo.ArgumentList.Add("-NoProfile");
        process.StartInfo.ArgumentList.Add("-NonInteractive");
        process.StartInfo.ArgumentList.Add("-Command");
        process.StartInfo.ArgumentList.Add("Start-Sleep -Seconds 30");
        process.Start();
        return process;
    }

    private static (int Pid, long StartTicks) StartAndStopOwner()
    {
        using var process = StartSleep();
        var pid = process.Id;
        var startTicks = process.StartTime.ToUniversalTime().Ticks;
        process.Kill();
        process.WaitForExit(5000);
        return (pid, startTicks);
    }

    private static string ExecutablePath(Process process) => process.MainModule?.FileName ?? PowerShellPath;

    private static void WriteManualEntry(string directory, string fileName, Process process, string executable, int ownerPid, long ownerStartTicks)
    {
        var json = $$"""
        {"schema_version":1,"slot":"strong","instance_id":"11111111111111111111111111111111","process_id":{{process.Id}},"process_start_time_utc_ticks":{{process.StartTime.ToUniversalTime().Ticks}},"owner_process_id":{{ownerPid}},"owner_process_start_time_utc_ticks":{{ownerStartTicks}},"server_executable":"{{executable.Replace("\\", "\\\\")}}","port":8091,"launched_at_utc":"{{DateTimeOffset.UtcNow:O}}"}
        """;
        File.WriteAllText(Path.Combine(directory, fileName), json);
    }

    private static bool ProcessExists(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void KillQuietly(Process process) => KillPidQuietly(process.Id);

    private static void KillPidQuietly(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(1000);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
