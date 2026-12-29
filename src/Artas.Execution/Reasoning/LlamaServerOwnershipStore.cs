using System.Diagnostics;
using System.Text.Json;

namespace Artas.Execution.Reasoning;

internal sealed class LlamaServerOwnershipStore
{
    private const int SchemaVersion = 1;
    private const int MaxEntryBytes = 4096;
    private const int MaxEntries = 64;
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(2);

    private readonly string _directory;

    public LlamaServerOwnershipStore(string runtimeCacheDirectory)
    {
        _directory = Path.Combine(runtimeCacheDirectory, "server-ownership");
    }

    public string InstanceId { get; } = Guid.NewGuid().ToString("N");

    public string DirectoryPath => _directory;

    public bool TryTrack(string slot, Process process, string serverExecutable, int port, out string error)
    {
        error = string.Empty;
        if (slot is not ("fast" or "strong"))
        {
            error = "unknown llama-server slot";
            return false;
        }

        try
        {
            if (process.HasExited)
            {
                error = "llama-server exited before ownership tracking";
                return false;
            }

            using var currentProcess = Process.GetCurrentProcess();
            var entry = new Entry(
                SchemaVersion,
                slot,
                InstanceId,
                process.Id,
                process.StartTime.ToUniversalTime().Ticks,
                Environment.ProcessId,
                currentProcess.StartTime.ToUniversalTime().Ticks,
                Path.GetFullPath(serverExecutable),
                port,
                DateTimeOffset.UtcNow);
            WriteAtomically(PathFor(slot), Serialize(entry));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
            return false;
        }
    }

    public void Untrack(string slot)
    {
        if (slot is not ("fast" or "strong"))
        {
            return;
        }

        try
        {
            var path = PathFor(slot);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    public ReconciliationResult ReconcileOrphanedServers()
    {
        var result = new ReconciliationResult();
        if (!OperatingSystem.IsWindows())
        {
            return result;
        }

        try
        {
            if (!Directory.Exists(_directory))
            {
                return result;
            }

            var files = Directory.EnumerateFiles(_directory, "*.json").Take(MaxEntries + 1).ToArray();
            if (files.Length > MaxEntries)
            {
                result.Degraded = true;
            }

            foreach (var path in files.Take(MaxEntries))
            {
                ReconcileFile(path, result);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            result.Degraded = true;
        }

        return result;
    }

    private void ReconcileFile(string path, ReconciliationResult result)
    {
        Entry? entry;
        try
        {
            if (new FileInfo(path).Length is 0 or > MaxEntryBytes)
            {
                QuarantineCorrupt(path, result);
                return;
            }

            entry = Parse(File.ReadAllText(path, System.Text.Encoding.UTF8));
            if (entry is null)
            {
                QuarantineCorrupt(path, result);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            QuarantineCorrupt(path, result);
            return;
        }

        if (string.Equals(entry.InstanceId, InstanceId, StringComparison.Ordinal))
        {
            return;
        }

        Process? process = null;
        try
        {
            process = Process.GetProcessById(entry.ProcessId);
        }
        catch (ArgumentException)
        {
            DeleteQuietly(path);
            result.StaleEntriesRemoved++;
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            result.Degraded = true;
            return;
        }

        using (process)
        {
            if (process.HasExited)
            {
                DeleteQuietly(path);
                result.StaleEntriesRemoved++;
                return;
            }

            var ownerDead = IsOwnerProcessDefinitelyDead(entry.OwnerProcessId, entry.OwnerProcessStartTimeUtcTicks);
            if (ownerDead is null)
            {
                result.Degraded = true;
                return;
            }

            if (ownerDead == false)
            {
                return;
            }

            if (!TryReadWindowsEvidence(process, out var evidence))
            {
                result.Degraded = true;
                return;
            }

            var startMatches = TimeSpan.FromTicks(Math.Abs(evidence.StartTimeUtcTicks - entry.ProcessStartTimeUtcTicks)) <= StartTimeTolerance;
            var executableMatches = SameExecutable(evidence.ExecutablePath, entry.ServerExecutable);
            if (!startMatches || !executableMatches)
            {
                DeleteQuietly(path);
                result.StaleEntriesRemoved++;
                return;
            }

            try
            {
                process.Kill(entireProcessTree: true);
                if (!process.WaitForExit(3000))
                {
                    result.Degraded = true;
                    return;
                }

                DeleteQuietly(path);
                result.OrphanedServersStopped++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                result.Degraded = true;
            }
        }
    }

    private string PathFor(string slot) => Path.Combine(_directory, InstanceId + "." + slot + ".json");

    private void WriteAtomically(string path, string json)
    {
        Directory.CreateDirectory(_directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };

            using (var stream = new FileStream(temporary, options))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void QuarantineCorrupt(string path, ReconciliationResult result)
    {
        try
        {
            var backup = path + ".corrupt." + Guid.NewGuid().ToString("N");
            File.Move(path, backup, overwrite: false);
            result.CorruptEntriesQuarantined++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            result.Degraded = true;
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    private static string Serialize(Entry entry)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema_version", entry.SchemaVersion);
            writer.WriteString("slot", entry.Slot);
            writer.WriteString("instance_id", entry.InstanceId);
            writer.WriteNumber("process_id", entry.ProcessId);
            writer.WriteNumber("process_start_time_utc_ticks", entry.ProcessStartTimeUtcTicks);
            writer.WriteNumber("owner_process_id", entry.OwnerProcessId);
            writer.WriteNumber("owner_process_start_time_utc_ticks", entry.OwnerProcessStartTimeUtcTicks);
            writer.WriteString("server_executable", entry.ServerExecutable);
            writer.WriteNumber("port", entry.Port);
            writer.WriteString("launched_at_utc", entry.LaunchedAtUtc);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static Entry? Parse(string json)
    {
        if (json.Length is 0 or > MaxEntryBytes)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var expected = new[]
        {
            "schema_version", "slot", "instance_id", "process_id", "process_start_time_utc_ticks", "owner_process_id", "owner_process_start_time_utc_ticks", "server_executable", "port", "launched_at_utc",
        };
        var properties = document.RootElement.EnumerateObject().Take(expected.Length + 1).ToArray();
        if (properties.Length != expected.Length
            || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length
            || properties.Any(property => !expected.Contains(property.Name, StringComparer.Ordinal)))
        {
            return null;
        }

        if (!document.RootElement.TryGetProperty("schema_version", out var schema) || schema.ValueKind != JsonValueKind.Number || schema.GetInt32() != SchemaVersion)
        {
            return null;
        }

        if (!TryReadString(document.RootElement, "slot", 12, out var slot) || slot is not ("fast" or "strong"))
        {
            return null;
        }

        if (!TryReadString(document.RootElement, "instance_id", 32, out var instanceId) || instanceId.Length != 32 || instanceId.Any(character => !char.IsAsciiHexDigit(character)))
        {
            return null;
        }

        if (!document.RootElement.TryGetProperty("process_id", out var pidElement) || pidElement.ValueKind != JsonValueKind.Number || !pidElement.TryGetInt32(out var pid) || pid <= 0)
        {
            return null;
        }

        if (!document.RootElement.TryGetProperty("process_start_time_utc_ticks", out var startElement) || startElement.ValueKind != JsonValueKind.Number || !startElement.TryGetInt64(out var startTicks) || startTicks <= 0)
        {
            return null;
        }

        if (!document.RootElement.TryGetProperty("owner_process_id", out var ownerPidElement) || ownerPidElement.ValueKind != JsonValueKind.Number || !ownerPidElement.TryGetInt32(out var ownerPid) || ownerPid <= 0)
        {
            return null;
        }

        if (!document.RootElement.TryGetProperty("owner_process_start_time_utc_ticks", out var ownerStartElement) || ownerStartElement.ValueKind != JsonValueKind.Number || !ownerStartElement.TryGetInt64(out var ownerStartTicks) || ownerStartTicks <= 0)
        {
            return null;
        }

        if (!TryReadString(document.RootElement, "server_executable", 1000, out var executable) || executable.Contains('\0') || !Path.IsPathFullyQualified(executable))
        {
            return null;
        }

        if (!document.RootElement.TryGetProperty("port", out var portElement) || portElement.ValueKind != JsonValueKind.Number || !portElement.TryGetInt32(out var port) || port is < 1 or > 65535)
        {
            return null;
        }

        if (!TryReadString(document.RootElement, "launched_at_utc", 80, out var launchedText) || !DateTimeOffset.TryParse(launchedText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var launchedAt))
        {
            return null;
        }

        return new Entry(SchemaVersion, slot, instanceId, pid, startTicks, ownerPid, ownerStartTicks, executable, port, launchedAt);
    }

    private static bool TryReadString(JsonElement root, string name, int maxChars, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = property.GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxChars)
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool? IsOwnerProcessDefinitelyDead(int processId, long startTimeUtcTicks)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited)
            {
                return true;
            }

            return TimeSpan.FromTicks(Math.Abs(process.StartTime.ToUniversalTime().Ticks - startTimeUtcTicks)) > StartTimeTolerance;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool TryReadWindowsEvidence(Process process, out WindowsProcessEvidence evidence)
    {
        evidence = default;
        try
        {
            if (process.HasExited)
            {
                return false;
            }

            var executable = process.MainModule?.FileName ?? string.Empty;
            if (executable.Length == 0)
            {
                return false;
            }

            evidence = new WindowsProcessEvidence(process.StartTime.ToUniversalTime().Ticks, executable);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool SameExecutable(string actual, string expected)
    {
        if (actual.Length == 0 || expected.Length == 0)
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class ReconciliationResult
    {
        public int OrphanedServersStopped { get; set; }

        public int StaleEntriesRemoved { get; set; }

        public int CorruptEntriesQuarantined { get; set; }

        public bool Degraded { get; set; }
    }

    private sealed record Entry(int SchemaVersion, string Slot, string InstanceId, int ProcessId, long ProcessStartTimeUtcTicks, int OwnerProcessId, long OwnerProcessStartTimeUtcTicks, string ServerExecutable, int Port, DateTimeOffset LaunchedAtUtc);

    private readonly record struct WindowsProcessEvidence(long StartTimeUtcTicks, string ExecutablePath);
}
