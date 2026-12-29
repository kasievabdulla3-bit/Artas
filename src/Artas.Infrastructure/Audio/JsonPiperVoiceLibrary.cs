using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Audio;
using Artas.Core.Errors;

namespace Artas.Infrastructure.Audio;

public sealed class JsonPiperVoiceLibrary(string path) : IPiperVoiceLibrary, IDisposable
{
    private const int MaxVoices = 32;
    private const int MaxDisplayNameChars = 80;
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<PiperVoiceProfile>> ListAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PiperVoiceMutationResult> ImportAsync(string displayName, string modelPath, CancellationToken cancellationToken)
    {
        var normalizedName = (displayName ?? string.Empty).Trim();
        var normalizedPath = (modelPath ?? string.Empty).Trim();
        if (normalizedName.Length is 0 or > MaxDisplayNameChars || normalizedName.Any(char.IsControl))
        {
            return new PiperVoiceMutationResult(false, "Voice display name must be 1–80 visible characters.");
        }

        var validationError = PiperSpeechBackend.ValidateVoiceModelFiles(normalizedPath);
        if (validationError is not null)
        {
            return new PiperVoiceMutationResult(false, validationError + ".");
        }

        normalizedPath = Path.GetFullPath(normalizedPath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var voices = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var existing = voices.FirstOrDefault(voice => string.Equals(voice.ModelPath, normalizedPath, ModelPathComparison));
            if (existing is not null)
            {
                return new PiperVoiceMutationResult(true, "Voice model is already in the library as '" + existing.DisplayName + "'; it was not duplicated.", existing);
            }

            if (voices.Count >= MaxVoices)
            {
                return new PiperVoiceMutationResult(false, "Piper voice library is limited to " + MaxVoices + " explicitly imported voices.");
            }

            var id = CreateId(normalizedPath, voices.Select(voice => voice.Id).ToHashSet(StringComparer.Ordinal));
            var profile = new PiperVoiceProfile(id, normalizedName, normalizedPath, new FileInfo(normalizedPath).Length, DateTimeOffset.UtcNow);
            voices.Add(profile);
            await SaveUnsafeAsync(voices, cancellationToken).ConfigureAwait(false);
            return new PiperVoiceMutationResult(true, "Voice '" + normalizedName + "' added to the local library; Artas did not copy, download, train, or license the voice model.", profile);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PiperVoiceMutationResult> RemoveAsync(string id, CancellationToken cancellationToken)
    {
        var normalizedId = (id ?? string.Empty).Trim();
        if (!IsValidId(normalizedId))
        {
            return new PiperVoiceMutationResult(false, "Voice id must be one exact bounded library id.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var voices = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var profile = voices.FirstOrDefault(voice => string.Equals(voice.Id, normalizedId, StringComparison.Ordinal));
            if (profile is null)
            {
                return new PiperVoiceMutationResult(false, "No Piper voice with this exact id is in the library.");
            }

            voices.Remove(profile);
            await SaveUnsafeAsync(voices, cancellationToken).ConfigureAwait(false);
            return new PiperVoiceMutationResult(true, "Voice '" + profile.DisplayName + "' removed from the library catalog; the user's model files were not deleted.", profile);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<PiperVoiceProfile>> LoadUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        if (File.ResolveLinkTarget(path, returnFinalTarget: false) is not null)
        {
            throw Invalid("Piper voice library must be a regular file, not a link.");
        }

        if (new FileInfo(path).Length > 64 * 1024)
        {
            throw Invalid("Piper voice library exceeds the 64 KiB bounded size.");
        }


        JsonNode? root;
        try
        {
            root = JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        }
        catch (JsonException ex)
        {
            throw Invalid("Piper voice library is not valid JSON: " + ex.Message);
        }

        if (root is not JsonObject obj || obj["voices"] is not JsonArray array || array.Count > MaxVoices)
        {
            throw Invalid("Piper voice library must contain a bounded 'voices' array.");
        }

        var voices = new List<PiperVoiceProfile>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonObject voiceObject)
            {
                throw Invalid("Every Piper voice entry must be an object.");
            }

            var profile = new PiperVoiceProfile(
                ReadString(voiceObject, "id") ?? string.Empty,
                ReadString(voiceObject, "display_name") ?? string.Empty,
                ReadString(voiceObject, "model_path") ?? string.Empty,
                ReadInt64(voiceObject, "size_bytes") ?? -1,
                ReadDateTimeOffset(voiceObject, "added_utc") ?? DateTimeOffset.MinValue);
            ValidateProfile(profile);
            if (voices.Any(existing => string.Equals(existing.Id, profile.Id, StringComparison.Ordinal) || string.Equals(existing.ModelPath, profile.ModelPath, ModelPathComparison)))
            {
                throw Invalid("Duplicate Piper voice id or model path in the library.");
            }

            voices.Add(profile);
        }

        return voices;
    }

    private async Task SaveUnsafeAsync(IReadOnlyList<PiperVoiceProfile> voices, CancellationToken cancellationToken)
    {
        var root = new JsonObject
        {
            ["voices"] = new JsonArray(voices.Select(voice => (JsonNode?)new JsonObject
            {
                ["id"] = voice.Id,
                ["display_name"] = voice.DisplayName,
                ["model_path"] = voice.ModelPath,
                ["size_bytes"] = voice.SizeBytes,
                ["added_utc"] = voice.AddedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            }).ToArray()),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(staged, root.ToJsonString(WriteOptions) + "\n", cancellationToken).ConfigureAwait(false);

            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    private static void ValidateProfile(PiperVoiceProfile profile)
    {
        if (!IsValidId(profile.Id))
        {
            throw Invalid("Piper voice id must be 1–64 lowercase letters, digits, '-' or '_' and start with a letter.");
        }

        if (profile.DisplayName.Length is 0 or > MaxDisplayNameChars || profile.DisplayName.Any(char.IsControl))
        {
            throw Invalid("Piper voice display name must be 1–80 visible characters.");
        }

        if (profile.ModelPath.Length is 0 or > 500 || profile.ModelPath.Any(char.IsControl) || !Path.IsPathFullyQualified(profile.ModelPath))
        {
            throw Invalid("Piper voice model path must be one bounded absolute path without control characters.");
        }

        if (profile.SizeBytes <= 0 || profile.SizeBytes > 512L * 1024 * 1024 || profile.AddedUtc == DateTimeOffset.MinValue)
        {
            throw Invalid("Piper voice metadata is incomplete or outside bounded limits.");
        }
    }

    private static string CreateId(string modelPath, HashSet<string> existingIds)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(modelPath))).ToLowerInvariant();
        for (var suffix = 0; suffix < 100; suffix++)
        {
            var id = "voice-" + hash[..8] + (suffix == 0 ? string.Empty : "-" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (existingIds.Add(id))
            {
                return id;
            }
        }

        throw Invalid("Could not allocate a bounded unique Piper voice id.");
    }

    private static StringComparison ModelPathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsValidId(string id) =>
        id.Length is >= 1 and <= 64
        && char.IsAsciiLetter(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
        && id.All(character => !char.IsUpper(character));

    private static string? ReadString(JsonObject obj, string name)
    {
        if (obj[name] is null)
        {
            throw Invalid("Piper voice field '" + name + "' is required.");
        }

        return obj[name] is JsonValue value && value.TryGetValue<string>(out var text)
            ? text
            : throw Invalid("Piper voice field '" + name + "' must be a string.");
    }

    private static long? ReadInt64(JsonObject obj, string name)
    {
        if (obj[name] is null)
        {
            throw Invalid("Piper voice field '" + name + "' is required.");
        }

        return obj[name] is JsonValue value && value.TryGetValue<long>(out var integer)
            ? integer
            : throw Invalid("Piper voice field '" + name + "' must be an integer.");
    }

    private static DateTimeOffset? ReadDateTimeOffset(JsonObject obj, string name)
    {
        var text = ReadString(obj, name);
        return DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var value)
            ? value
            : throw Invalid("Piper voice field '" + name + "' must be a round-trip UTC timestamp.");
    }

    private static ArtasException Invalid(string message) => new(ArtasErrorCode.InvalidInput, message);
}
