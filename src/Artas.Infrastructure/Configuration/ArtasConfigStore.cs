using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Configuration;
using Artas.Core.Errors;
using Artas.Core.Security;

namespace Artas.Infrastructure.Configuration;

public sealed class ArtasConfigStore : IArtasConfigStore, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public ArtasConfigStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Config file path is empty.", nameof(filePath));
        }

        _filePath = Path.GetFullPath(filePath);
    }

    public static string UserDataDirectory() => Artas.Core.Paths.ArtasPaths.DataDirectory;

    public static ArtasConfigStore ForCurrentUser() => new(Path.Combine(UserDataDirectory(), "artas_config.json"));

    public async Task<ArtasConfigLoadResult> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new ArtasConfigLoadResult(ArtasConfigLoadStatus.MissingUsingDefaults, ArtasConfigValidator.CreateDefaults(), []);
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false));
        }
        catch (JsonException)
        {
            PreserveCorruptBackup();
            return new ArtasConfigLoadResult(
                ArtasConfigLoadStatus.CorruptUsingFailClosedDefaults,
                ApplyFailClosedPrivacy(ArtasConfigValidator.CreateDefaults()),
                ["configuration file is corrupt; existing file was preserved and in-memory settings were fail-closed"]);
        }

        if (parsed is not JsonObject raw)
        {
            var invalid = ArtasConfigValidator.Validate(null);
            return CorruptLoadResult(invalid.Warnings);
        }

        JsonObject migrated;
        bool migrationChanged;
        IReadOnlyList<string> migrationWarnings;
        ConfigValidationResult validation;
        try
        {
            migrated = Migrate(raw, out migrationChanged, out migrationWarnings);
            RemoveSecretKeys(migrated);
            validation = ArtasConfigValidator.Validate(migrated);
        }
        catch (ArgumentException)
        {
            PreserveCorruptBackup();
            return CorruptLoadResult(["configuration file contains duplicate or structurally invalid settings; existing file was preserved and in-memory settings were fail-closed"]);
        }

        var warnings = migrationWarnings.Concat(validation.Warnings).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var status = migrationChanged ? ArtasConfigLoadStatus.Migrated : ArtasConfigLoadStatus.Valid;
        if (migrationChanged && TryPreserveMigrationBackup())
        {
            await WriteAtomicallyAsync(migrated, cancellationToken).ConfigureAwait(false);
        }

        return new ArtasConfigLoadResult(status, validation.Settings, warnings);
    }

    public async Task SavePatchAsync(IReadOnlyDictionary<string, JsonNode?> patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(patch);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (patch.Keys.Any(SecretKeyClassifier.IsSecretKeyName))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "API keys and secrets are forbidden in ordinary configuration storage.");
            }

            JsonObject existing = [];
            if (File.Exists(_filePath))
            {
                JsonNode? parsed;
                try
                {
                    parsed = JsonNode.Parse(await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false));
                }
                catch (JsonException ex)
                {
                    PreserveCorruptBackup();
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Existing configuration is corrupt and was not overwritten.", _filePath, ex);
                }

                if (parsed is not JsonObject parsedObject)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Existing configuration root is not an object and was not overwritten.", _filePath);
                }

                bool migrationChanged;
                try
                {
                    existing = Migrate(parsedObject, out migrationChanged, out _);
                }
                catch (ArgumentException ex)
                {
                    PreserveCorruptBackup();
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Existing configuration contains duplicate or structurally invalid settings and was not overwritten.", _filePath, ex);
                }
                if (migrationChanged && !TryPreserveMigrationBackup())
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Configuration migration backup failed; refusing to overwrite user configuration.", _filePath);
                }
            }

            RemoveSecretKeys(existing);

            foreach (var (key, value) in patch)
            {
                if (value is null)
                {
                    existing.Remove(key);
                }
                else
                {
                    existing[key] = value.DeepClone();
                }
            }

            if (!TryGetSchemaVersion(existing, out var schemaVersion) || schemaVersion <= ArtasConfigValidator.SchemaVersion)
            {
                existing["config_schema_version"] = JsonValue.Create(ArtasConfigValidator.SchemaVersion);
            }

            await WriteAtomicallyAsync(existing, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose() => _writeLock.Dispose();

    private static ArtasConfigLoadResult CorruptLoadResult(IReadOnlyList<string> warnings) =>
        new(
            ArtasConfigLoadStatus.CorruptUsingFailClosedDefaults,
            ApplyFailClosedPrivacy(ArtasConfigValidator.CreateDefaults()),
            warnings.Count == 0 ? ["configuration file is corrupt; existing file was preserved and in-memory settings were fail-closed"] : warnings);

    private static bool TryGetSchemaVersion(JsonObject settings, out int version)
    {
        version = 0;
        return settings.TryGetPropertyValue("config_schema_version", out var node)
            && node?.GetValueKind() == JsonValueKind.Number
            && node.AsValue().TryGetValue(out version)
            && version >= 1;
    }

    private static void RemoveSecretKeys(JsonObject settings)
    {
        foreach (var key in settings.Select(pair => pair.Key).Where(SecretKeyClassifier.IsSecretKeyName).ToArray())
        {
            settings.Remove(key);
        }
    }

    private static JsonObject Migrate(JsonObject raw, out bool changed, out IReadOnlyList<string> warnings)
    {
        var data = (JsonObject)raw.DeepClone();
        var warningList = new List<string>();
        var version = 1;
        if (data.TryGetPropertyValue("config_schema_version", out var versionNode) && versionNode?.GetValueKind() == JsonValueKind.Number)
        {
            if (!versionNode.AsValue().TryGetValue<int>(out version) || version < 1)
            {
                version = 1;
                warningList.Add("config_schema_version");
            }
        }
        else if (data.ContainsKey("config_schema_version"))
        {
            warningList.Add("config_schema_version");
        }

        changed = false;
        if (version > ArtasConfigValidator.SchemaVersion)
        {
            warnings = warningList;
            return data;
        }

        if (version < 2)
        {
            foreach (var staleKey in new[] { "overlay_enabled", "overlay_width", "overlay_height", "overlay_hide_after", "window_width", "window_height" })
            {
                changed |= data.Remove(staleKey);
            }

            version = 2;
        }

        if (!data.TryGetPropertyValue("config_schema_version", out var existingVersion) || existingVersion?.GetValueKind() != JsonValueKind.Number || !existingVersion.AsValue().TryGetValue<int>(out var existingVersionNumber) || existingVersionNumber != version)
        {
            data["config_schema_version"] = JsonValue.Create(version);
            changed = true;
        }

        warnings = warningList;
        return data;
    }

    private static JsonObject ApplyFailClosedPrivacy(JsonObject settings)
    {
        settings["privacy_mode"] = "local_only";
        settings["deepseek_enabled"] = false;
        settings["privacy_custom_allow_cloud"] = false;
        settings["privacy_custom_allow_file_context"] = false;
        settings["privacy_custom_allow_memory_context"] = false;
        return settings;
    }

    private async Task WriteAtomicallyAsync(JsonObject data, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, data.ToJsonString(SerializerOptions), cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private void PreserveCorruptBackup()
    {
        try
        {
            var backupPath = _filePath + ".corrupt-backup";
            var raw = File.ReadAllText(_filePath);
            File.WriteAllText(backupPath, SecretTextRedactor.Redact(raw));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private bool TryPreserveMigrationBackup()
    {
        try
        {
            var backupPath = _filePath + ".pre-v2-migration-backup";
            var raw = File.ReadAllText(_filePath);
            File.WriteAllText(backupPath, SecretTextRedactor.Redact(raw));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
