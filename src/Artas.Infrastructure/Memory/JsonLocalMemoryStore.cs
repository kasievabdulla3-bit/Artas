using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Artas.Core.Memory;
using Artas.Core.Privacy;
using Artas.Core.Security;

namespace Artas.Infrastructure.Memory;

public sealed class JsonLocalMemoryStore : ILocalMemoryStore
{
    public const int SchemaVersion = 2;
    private const int TaskLimit = 300;
    private const int FactLimit = 500;
    private const int MaxStoreBytes = 1024 * 1024;
    private const int MaxCorruptBackupBytes = 256 * 1024;
    private static readonly Regex ToolNamePattern = new("^[a-z0-9_]{1,60}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex TokenPattern = new(@"[\w-]+", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly (string Tool, string[] Needles)[] ToolHints =
    [
        ("create_archive", ["архивируй", "сожми", "zip", "архив"]),
        ("extract_archive", ["распак", "извлек", "разархив"]),
        ("take_screenshot", ["скриншот", "снимок экрана", "screenshot"]),
        ("set_clipboard", ["буфер", "clipboard"]),
        ("get_clipboard", ["буфер", "clipboard"]),
        ("set_volume", ["громк", "звук", "volume"]),
        ("focus_window", ["переключись на окно", "активируй окно", "фокус окна"]),
        ("close_window", ["закрой окно", "закрыть окно"]),
        ("search_files", ["найди файл", "поищи файл", "search file"]),
        ("list_processes", ["какие процессы", "что грузит", "загрузка процессов"]),
        ("terminate_process", ["заверши процесс", "останови процесс", "terminate process"]),
        ("launch_app", ["запусти", "открой приложение", "launch"]),
    ];

    private readonly string _path;
    private readonly object _sync = new();
    private bool _migrationChecked;

    public JsonLocalMemoryStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Memory path is empty.", nameof(path));
        }

        _path = path;
    }

    private void EnsureMigrated()
    {
        if (_migrationChecked)
        {
            return;
        }

        MigrateLegacyStore();
        _migrationChecked = true;
    }

    public LocalMemorySnapshot Load()
    {
        lock (_sync)
        {
            EnsureMigrated();
            return ReadStore().Snapshot;
        }
    }

    public bool RememberTask(string objective, bool success, int steps, string route, IReadOnlyList<string> tools)
    {
        lock (_sync)
        {
            EnsureMigrated();
            var loaded = ReadStore();
            var cleanObjective = Clean(objective, 240);
            if (cleanObjective.Length == 0)
            {
                return false;
            }

            if (loaded.Corrupt)
            {
                return false;
            }

            var tasks = loaded.Tasks.Where(task => task.Objective != cleanObjective).ToList();
            var cleanTools = new List<string>();
            foreach (var tool in tools)
            {
                if (ToolNamePattern.IsMatch(tool) && !cleanTools.Contains(tool, StringComparer.Ordinal))
                {
                    cleanTools.Add(tool);
                }
            }

            tasks.Insert(0, new LocalMemoryTask(cleanObjective, success, Math.Clamp(steps, 0, 1000), CleanRoute(route), cleanTools.Take(10).ToArray(), DateTimeOffset.UtcNow));
            loaded.Tasks = tasks.Take(TaskLimit).ToList();
            PrepareWrite(loaded);
            WriteStore(loaded);
            return true;
        }
    }

    public bool RememberFact(string key, string value)
    {
        lock (_sync)
        {
            EnsureMigrated();
            var cleanKey = NormalizeKey(key);
            var cleanValue = Clean(value, 300);
            if (cleanKey.Length == 0 || cleanValue.Length == 0)
            {
                return false;
            }

            var loaded = ReadStore();
            if (loaded.Corrupt || (!loaded.Facts.ContainsKey(cleanKey) && loaded.Facts.Count >= FactLimit))
            {
                return false;
            }

            loaded.Facts[cleanKey] = new LocalMemoryFact(cleanKey, cleanValue, DateTimeOffset.UtcNow);
            PrepareWrite(loaded);
            WriteStore(loaded);
            return true;
        }
    }

    public bool UpdateFact(LocalMemoryFact expected, string value)
    {
        lock (_sync)
        {
            EnsureMigrated();
            var cleanKey = expected.Key;
            var cleanValue = Clean(value, 300);
            if (cleanKey.Length == 0 || cleanValue.Length == 0)
            {
                return false;
            }

            var loaded = ReadStore();
            if (!loaded.Facts.TryGetValue(cleanKey, out var current) || current != expected)
            {
                return false;
            }

            loaded.Facts[cleanKey] = new LocalMemoryFact(cleanKey, cleanValue, DateTimeOffset.UtcNow);
            PrepareWrite(loaded);
            WriteStore(loaded);
            return true;
        }
    }

    public bool ForgetFact(LocalMemoryFact expected)
    {
        lock (_sync)
        {
            EnsureMigrated();
            var cleanKey = expected.Key;
            var loaded = ReadStore();
            if (!loaded.Facts.TryGetValue(cleanKey, out var current) || current != expected)
            {
                return false;
            }

            loaded.Facts.Remove(cleanKey);
            PrepareWrite(loaded);
            WriteStore(loaded);
            return true;
        }
    }

    public bool ForgetTask(LocalMemoryTask expected)
    {
        lock (_sync)
        {
            EnsureMigrated();
            var loaded = ReadStore();
            var index = loaded.Tasks.FindIndex(task => TasksEqual(task, expected));
            if (index < 0)
            {
                return false;
            }

            loaded.Tasks.RemoveAt(index);
            PrepareWrite(loaded);
            WriteStore(loaded);
            return true;
        }
    }

    public bool Clear(LocalMemorySnapshot expected)
    {
        lock (_sync)
        {
            EnsureMigrated();
            var loaded = ReadStore();
            if (!string.Equals(LocalMemoryFingerprint.ForSnapshot(loaded.Snapshot), LocalMemoryFingerprint.ForSnapshot(expected), StringComparison.Ordinal))
            {
                return false;
            }

            loaded.Facts.Clear();
            loaded.Tasks.Clear();
            PrepareWrite(loaded);
            WriteStore(loaded);
            return true;
        }
    }

    public string RelevantContext(string query, int limit = 5, int maxChars = 900)
    {
        ArgumentNullException.ThrowIfNull(query);
        var qtokens = Tokens(query);
        if (qtokens.Count == 0)
        {
            return string.Empty;
        }

        var snapshot = Load();
        var hintedTools = ToolHints.Where(hint => hint.Needles.Any(needle => query.Contains(needle, StringComparison.OrdinalIgnoreCase))).Select(hint => hint.Tool).ToHashSet(StringComparer.Ordinal);
        var candidates = new List<(double Score, string Line)>();
        foreach (var task in snapshot.Tasks.Take(20))
        {
            if (!task.Success)
            {
                continue;
            }

            var lexical = Overlap(qtokens, task.Objective);
            var toolOverlap = hintedTools.Count == 0 ? 0 : task.Tools.Intersect(hintedTools, StringComparer.Ordinal).Count() / (double)hintedTools.Count;
            if (lexical == 0 && toolOverlap < 1.0)
            {
                continue;
            }

            var score = lexical + Math.Min(.45, toolOverlap * .45);
            if (score <= 0)
            {
                continue;
            }

            var tools = task.Tools.Count == 0 ? string.Empty : "; инструменты: " + string.Join(", ", task.Tools);
            candidates.Add((score, $"- похожая выполненная задача: {task.Objective} ({task.Steps} шагов{tools})"));
        }

        foreach (var fact in snapshot.Facts.Values)
        {
            var text = fact.Key + ": " + fact.Value;
            var overlap = Overlap(qtokens, text);
            if (overlap > 0)
            {
                candidates.Add((overlap + .15, "- факт: " + text));
            }
        }

        var lines = candidates.OrderByDescending(candidate => candidate.Score).Take(Math.Clamp(limit, 1, 10)).Select(candidate => ExternalTextSanitizer.SanitizeSingleLine(candidate.Line, 260));
        var context = string.Join('\n', lines);
        return context[..Math.Min(Math.Clamp(maxChars, 100, 4000), context.Length)];
    }


    public static string NormalizeKey(string key) => LocalMemoryText.NormalizeKey(key);

    private void MigrateLegacyStore()
    {
        lock (_sync)
        {
            var loaded = ReadStore();
            if (loaded.SchemaVersion >= SchemaVersion && loaded.SchemaVersionKnown)
            {
                return;
            }

            loaded.SchemaVersion = SchemaVersion;
            PrepareWrite(loaded);
            WriteStore(loaded);
        }
    }

    private LoadedStore ReadStore()
    {
        var facts = new Dictionary<string, LocalMemoryFact>(StringComparer.Ordinal);
        var tasks = new List<LocalMemoryTask>();
        var schemaKnown = false;
        var schemaVersion = 1;
        if (!File.Exists(_path))
        {
            return new LoadedStore(facts, tasks, SchemaVersion, true, false);
        }

        try
        {
            if (new FileInfo(_path).Length > MaxStoreBytes)
            {
                throw new InvalidDataException("local memory store exceeds bounded size");
            }

            if (JsonNode.Parse(File.ReadAllText(_path)) is not JsonObject root)
            {
                throw new JsonException("memory root is not an object");
            }

            schemaVersion = root["schema_version"]?.GetValue<int?>() ?? 1;
            schemaKnown = true;
            if (schemaVersion > SchemaVersion)
            {
                throw new InvalidDataException("local memory schema is newer than this application");
            }

            if (root["facts"] is JsonObject factObject)
            {
                if (factObject.Count > FactLimit)
                {
                    throw new InvalidDataException("local memory facts exceed bounded count");
                }

                foreach (var pair in factObject)
                {
                    if (pair.Value is not JsonObject item)
                    {
                        throw new InvalidDataException("local memory fact entry is malformed");
                    }

                    var value = item["value"]?.GetValue<string>() ?? string.Empty;
                    if (pair.Key.Length == 0 || pair.Key.Length > 80 || value.Length == 0 || value.Length > 300)
                    {
                        throw new InvalidDataException("local memory fact entry exceeds bounded shape");
                    }

                    facts[pair.Key] = new LocalMemoryFact(pair.Key, value, ReadTimestamp(item));
                }
            }

            if (root["tasks"] is JsonArray taskArray)
            {
                if (taskArray.Count > TaskLimit)
                {
                    throw new InvalidDataException("local memory tasks exceed bounded count");
                }

                foreach (var node in taskArray)
                {
                    if (node is not JsonObject item)
                    {
                        throw new InvalidDataException("local memory task entry is malformed");
                    }

                    var objective = item["objective"]?.GetValue<string>() ?? string.Empty;
                    if (objective.Length == 0 || objective.Length > 240)
                    {
                        throw new InvalidDataException("local memory task entry exceeds bounded shape");
                    }

                    var tools = Array.Empty<string>();
                    if (item["tools"] is JsonArray toolArray)
                    {
                        if (toolArray.Count > 10)
                        {
                            throw new InvalidDataException("local memory task tools exceed bounded count");
                        }

                        var parsedTools = new List<string>(toolArray.Count);
                        foreach (var toolNode in toolArray)
                        {
                            if (toolNode is not JsonValue toolValue || toolValue.GetValue<string>() is not { } tool || !ToolNamePattern.IsMatch(tool))
                            {
                                throw new InvalidDataException("local memory task tool is malformed");
                            }

                            parsedTools.Add(tool);
                        }

                        tools = parsedTools.ToArray();
                    }

                    tasks.Add(new LocalMemoryTask(
                        objective,
                        item["success"]?.GetValue<bool>() is true,
                        Math.Clamp(item["steps"]?.GetValue<int?>() ?? 1, 0, 1000),
                        CleanRoute(item["route"]?.GetValue<string>() ?? "local"),
                        tools,
                        ReadTimestamp(item)));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or InvalidDataException)
        {
            return new LoadedStore(new Dictionary<string, LocalMemoryFact>(StringComparer.Ordinal), [], SchemaVersion, true, true)
            {
                CorruptContentFingerprint = ReadCorruptContentFingerprint(),
            };
        }

        return new LoadedStore(facts, tasks, schemaVersion, schemaKnown, false);
    }

    private string ReadCorruptContentFingerprint()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            var bytes = new byte[(int)Math.Min(length, MaxStoreBytes)];
            stream.ReadExactly(bytes);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + hash + (length > bytes.Length ? ":truncated" : string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "unreadable";
        }
    }

    private void PrepareWrite(LoadedStore store)
    {
        if (store.Corrupt && !CreateCorruptBackup())
        {
            throw new IOException("Refusing to overwrite corrupt local memory before a redacted backup is written.");
        }
    }


    private static FileStreamOptions OwnerOnlyCreateOptions()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };

        return options;
    }

    private void WriteStore(LoadedStore store)
    {
        var root = new JsonObject
        {
            ["schema_version"] = SchemaVersion,
            ["facts"] = new JsonObject(),
            ["tasks"] = new JsonArray(),
        };
        foreach (var fact in store.Facts.Values.OrderByDescending(fact => fact.SavedAt))
        {
            root["facts"]![fact.Key] = new JsonObject
            {
                ["value"] = fact.Value,
                ["ts"] = fact.SavedAt.ToUnixTimeMilliseconds() / 1000.0,
            };
        }

        foreach (var task in store.Tasks)
        {
            root["tasks"]!.AsArray().Add(new JsonObject
            {
                ["ts"] = task.SavedAt.ToUnixTimeMilliseconds() / 1000.0,
                ["objective"] = task.Objective,
                ["success"] = task.Success,
                ["steps"] = task.Steps,
                ["route"] = task.Route,
                ["tools"] = new JsonArray(task.Tools.Select(tool => JsonValue.Create(tool)).ToArray()),
            });
        }

        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = OwnerOnlyCreateOptions();
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(root.ToJsonString());
            }

            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private bool CreateCorruptBackup()
    {
        try
        {
            var fileLength = new FileInfo(_path).Length;
            var bytes = new byte[(int)Math.Min(MaxCorruptBackupBytes, fileLength)];
            using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                stream.ReadExactly(bytes);
            }

            var (redacted, _) = PrivacyGateway.Redact(Encoding.UTF8.GetString(bytes));
            if (fileLength > bytes.Length)
            {
                redacted += "\n[truncated corrupt memory backup]";
            }

            var backup = _path + ".corrupt-backup";
            if (File.Exists(backup))
            {
                backup = _path + ".corrupt-backup-" + Guid.NewGuid().ToString("N");
            }

            var options = OwnerOnlyCreateOptions();
            using (var stream = new FileStream(backup, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(redacted);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static DateTimeOffset ReadTimestamp(JsonObject item)
    {
        try
        {
            if (item["ts"]?.GetValue<double>() is { } seconds && seconds >= 0 && seconds < 4102444800)
            {
                return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
        }

        return DateTimeOffset.UnixEpoch;
    }

    private static string Clean(string text, int limit) => LocalMemoryText.Clean(text, limit);

    private static string CleanRoute(string route)
    {
        var candidate = route ?? string.Empty;
        return Regex.IsMatch(candidate, "^[a-z0-9_-]{1,40}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)) ? candidate : "local";
    }

    private static HashSet<string> Tokens(string text) => TokenPattern.Matches(text.ToLowerInvariant()).Select(match => Stem(match.Value)).Where(token => token.Length >= 3).ToHashSet(StringComparer.Ordinal);

    private static double Overlap(HashSet<string> queryTokens, string text)
    {
        var tokens = Tokens(text);
        return tokens.Count == 0 ? 0 : queryTokens.Intersect(tokens).Count() / (double)Math.Max(1, queryTokens.Count);
    }

    private static string Stem(string token)
    {
        foreach (var suffix in new[] { "ами", "ями", "ого", "его", "ому", "ему", "ыми", "ими", "ах", "ях", "ов", "ей", "ам", "ям", "ой", "ую", "юю", "ing", "ed", "es", "s", "а", "я", "ы", "и", "е", "у", "ю", "о" })
        {
            if (token.EndsWith(suffix, StringComparison.Ordinal) && token.Length - suffix.Length >= 4)
            {
                return token[..^suffix.Length];
            }
        }

        return token;
    }

    private static bool TasksEqual(LocalMemoryTask left, LocalMemoryTask right) =>
        string.Equals(left.Objective, right.Objective, StringComparison.Ordinal)
        && left.Success == right.Success
        && left.Steps == right.Steps
        && string.Equals(left.Route, right.Route, StringComparison.Ordinal)
        && left.SavedAt == right.SavedAt
        && left.Tools.SequenceEqual(right.Tools, StringComparer.Ordinal);

    private sealed class LoadedStore(Dictionary<string, LocalMemoryFact> facts, List<LocalMemoryTask> tasks, int schemaVersion, bool schemaVersionKnown, bool corrupt)
    {
        public Dictionary<string, LocalMemoryFact> Facts { get; } = facts;
        public List<LocalMemoryTask> Tasks { get; set; } = tasks;
        public int SchemaVersion { get; set; } = schemaVersion;
        public bool SchemaVersionKnown { get; } = schemaVersionKnown;
        public bool Corrupt { get; } = corrupt;
        public string? CorruptContentFingerprint { get; init; }
        public LocalMemorySnapshot Snapshot => new(new Dictionary<string, LocalMemoryFact>(Facts, StringComparer.Ordinal), Tasks.ToArray(), Corrupt, CorruptContentFingerprint);
    }
}
