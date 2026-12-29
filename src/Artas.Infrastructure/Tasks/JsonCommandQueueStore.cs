using System.Globalization;
using System.Text.Json;
using Artas.Core.Security;
using Artas.Core.Tasks;

namespace Artas.Infrastructure.Tasks;

public sealed class JsonCommandQueueStore : ICommandQueueStore
{
    private const int SchemaVersion = 1;
    private const long MaxQueueBytes = 128 * 1024;
    private const int MaxCommands = 10;
    private const int MaxCommandChars = 4000;
    private const int MaxPathChars = 2000;
    private readonly string _path;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
    };

    public JsonCommandQueueStore(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Command queue path must be absolute.", nameof(path));
        }

        _path = path;
    }

    public IReadOnlyList<PersistedQueuedCommand> Load(out string? errorMessage)
    {
        errorMessage = null;
        if (!File.Exists(_path))
        {
            return [];
        }

        try
        {
            byte[] bytes;
            using (var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length == 0 || stream.Length > MaxQueueBytes)
                {
                    errorMessage = CorruptQueueError("Сохранённая очередь команд повреждена или слишком большая.");
                    return [];
                }

                bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
            }

            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !HasExactProperties(root, "schema_version", "payload", "integrity")
                || !root.TryGetProperty("schema_version", out var schemaVersion)
                || schemaVersion.ValueKind != JsonValueKind.Number
                || !schemaVersion.TryGetInt32(out var version)
                || version != SchemaVersion)
            {
                errorMessage = CorruptQueueError("Сохранённая очередь команд имеет неподдерживаемую схему.");
                return [];
            }

            if (!root.TryGetProperty("payload", out var payload)
                || payload.ValueKind != JsonValueKind.Object
                || !HasExactProperties(payload, "commands")
                || !root.TryGetProperty("integrity", out var integrity)
                || integrity.ValueKind != JsonValueKind.Object
                || !HasExactProperties(integrity, "algorithm", "hash")
                || !TryReadBoundedString(integrity, "algorithm", 20, out var algorithm)
                || algorithm != "sha256"
                || !TryReadBoundedString(integrity, "hash", 64, out var expectedHash)
                || expectedHash.Length != 64
                || !string.Equals(expectedHash, PayloadHash(payload.GetRawText()), StringComparison.Ordinal))
            {
                errorMessage = CorruptQueueError("Сохранённая очередь команд повреждена или не прошла проверку целостности.");
                return [];
            }

            if (!payload.TryGetProperty("commands", out var commandsElement) || commandsElement.ValueKind != JsonValueKind.Array)
            {
                errorMessage = CorruptQueueError("Сохранённая очередь команд повреждена.");
                return [];
            }

            var items = commandsElement.EnumerateArray().Take(MaxCommands + 1).ToArray();
            if (items.Length > MaxCommands)
            {
                errorMessage = CorruptQueueError("Сохранённая очередь команд превышает безопасный лимит.");
                return [];
            }

            var result = new List<PersistedQueuedCommand>(items.Length);
            var seenIds = new HashSet<Guid>();
            foreach (var item in items)
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !HasExactProperties(item, "id", "command", "trusted_root_path", "enqueued_at")
                    || !TryReadBoundedString(item, "id", 64, out var idText)
                    || !Guid.TryParseExact(idText, "D", out var id)
                    || !seenIds.Add(id)
                    || !TryReadBoundedString(item, "command", MaxCommandChars, out var command)
                    || command.Length == 0
                    || command.Contains('\0', StringComparison.Ordinal)
                    || !TryReadPossiblyEmptyBoundedString(item, "trusted_root_path", MaxPathChars, out var trustedRootPath)
                    || trustedRootPath.Contains('\0', StringComparison.Ordinal)
                    || !TryReadBoundedString(item, "enqueued_at", 64, out var enqueuedAtText)
                    || !DateTimeOffset.TryParse(enqueuedAtText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var enqueuedAt))
                {
                    errorMessage = CorruptQueueError("Сохранённая очередь команд содержит недопустимую команду.");
                    return [];
                }

                result.Add(new PersistedQueuedCommand(id, command, trustedRootPath, enqueuedAt));
            }

            return result;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            errorMessage = CorruptQueueError("Не удалось прочитать сохранённую очередь команд.");
            return [];
        }
    }

    public bool TrySave(IReadOnlyList<PersistedQueuedCommand> commands, out string? errorMessage)
    {
        errorMessage = null;
        if (!IsSaveable(commands, out var validationError))
        {
            errorMessage = validationError;
            return false;
        }

        try
        {
            if (commands.Count == 0)
            {
                return TryClear(out errorMessage);
            }

            var items = commands.Select(command => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = command.Id.ToString("D", CultureInfo.InvariantCulture),
                ["command"] = command.Command,
                ["trusted_root_path"] = command.TrustedRootPath,
                ["enqueued_at"] = command.EnqueuedAtUtc.ToString("O", CultureInfo.InvariantCulture),
            }).ToArray();
            var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["commands"] = items,
            };
            var payloadJson = JsonSerializer.Serialize(payload, SerializerOptions);
            var json = "{\"schema_version\":" + SchemaVersion.ToString(CultureInfo.InvariantCulture) + ",\"payload\":" + payloadJson + ",\"integrity\":{\"algorithm\":\"sha256\",\"hash\":\"" + PayloadHash(payloadJson) + "\"}}";
            if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxQueueBytes)
            {
                errorMessage = "Очередь команд слишком большая для безопасного сохранения.";
                return false;
            }

            WriteAtomically(json);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            errorMessage = "Не удалось сохранить очередь команд: " + error.Message;
            return false;
        }
    }

    public bool TryClear(out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            errorMessage = "Не удалось удалить сохранённую очередь команд: " + error.Message;
            return false;
        }
    }

    private static bool IsSaveable(IReadOnlyList<PersistedQueuedCommand> commands, out string? error)
    {
        error = null;
        if (commands.Count > MaxCommands)
        {
            error = "Очередь команд превышает безопасный лимит.";
            return false;
        }

        var seenIds = new HashSet<Guid>();
        foreach (var command in commands)
        {
            if (command.Id == Guid.Empty
                || !seenIds.Add(command.Id)
                || string.IsNullOrWhiteSpace(command.Command)
                || command.Command.Length > MaxCommandChars
                || command.Command.Contains('\0', StringComparison.Ordinal)
                || SecretTextRedactor.ContainsLikelySecret(command.Command)
                || command.TrustedRootPath.Length > MaxPathChars
                || command.TrustedRootPath.Contains('\0', StringComparison.Ordinal))
            {
                error = "Очередь содержит команду, которую нельзя сохранить без потери точности или которая выглядит как секрет.";
                return false;
            }
        }

        return true;
    }

    private string CorruptQueueError(string message)
    {
        try
        {
            if (!File.Exists(_path))
            {
                return message + " Исходный файл уже отсутствует; ничего не выполняется автоматически.";
            }

            var backupPath = _path + ".corrupt-backup";
            if (File.Exists(backupPath))
            {
                backupPath = _path + ".corrupt-" + Guid.NewGuid().ToString("N") + ".backup";
            }

            File.Move(_path, backupPath, overwrite: false);
            var permissionsHardened = true;

            return message + " Исходный файл сохранён рядом как " + Path.GetFileName(backupPath) + (permissionsHardened ? string.Empty : ", но права доступа к копии усилить не удалось") + "; очередь не восстановлена и ничего не выполняется автоматически.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return message + " Исходный файл не удалось переместить в резервную копию; удалите повреждённый command_queue.json в данных Artas. Очередь не восстановлена.";
        }
    }

    private void WriteAtomically(string json)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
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

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string PayloadHash(string payloadJson) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payloadJson))).ToLowerInvariant();

    private static bool HasExactProperties(JsonElement element, params string[] expected)
    {
        var properties = element.EnumerateObject().Take(expected.Length + 1).ToArray();
        return properties.Length == expected.Length
            && properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() == properties.Length
            && properties.All(property => expected.Contains(property.Name, StringComparer.Ordinal));
    }

    private static bool TryReadBoundedString(JsonElement element, string name, int maxChars, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String
            || property.GetString() is not { } text
            || text.Length == 0
            || text.Length > maxChars)
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool TryReadPossiblyEmptyBoundedString(JsonElement element, string name, int maxChars, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String
            || property.GetString() is not { } text
            || text.Length > maxChars)
        {
            return false;
        }

        value = text;
        return true;
    }
}
