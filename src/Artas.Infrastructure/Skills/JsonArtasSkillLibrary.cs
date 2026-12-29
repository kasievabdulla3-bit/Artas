using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Errors;
using Artas.Core.Skills;

namespace Artas.Infrastructure.Skills;

public sealed class JsonArtasSkillLibrary(string path) : IArtasSkillLibrary, IDisposable
{
    public const int MaxSkills = 32;
    public const int MaxNameChars = 80;
    public const int MaxSkillChars = 12000;
    public const int MaxEnabledChars = 24000;
    private const int MaxStoreBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string StorePath { get; } = Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? throw new ArgumentException("Skill library path is empty.", nameof(path)) : path);

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<ArtasSkillProfile>> ListAsync(CancellationToken cancellationToken)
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

    public async Task<ArtasSkillMutationResult> ImportAsync(string name, string content, CancellationToken cancellationToken)
    {
        if (!TryNormalizeName(name, out var normalizedName, out var nameError))
        {
            return new ArtasSkillMutationResult(false, nameError!);
        }

        if (!TryNormalizeContent(content, out var normalizedContent, out var contentError))
        {
            return new ArtasSkillMutationResult(false, contentError!);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skills = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            if (skills.Count >= MaxSkills)
            {
                return new ArtasSkillMutationResult(false, "Skill library is limited to " + MaxSkills + " Markdown skills.");
            }

            if (skills.Any(skill => string.Equals(skill.Name, normalizedName, StringComparison.OrdinalIgnoreCase)))
            {
                return new ArtasSkillMutationResult(false, "A skill with this name already exists; delete it before re-importing.");
            }

            if (EnabledContentChars(skills) + normalizedContent.Length > MaxEnabledChars)
            {
                return new ArtasSkillMutationResult(false, "Enabled skill instructions would exceed the bounded " + MaxEnabledChars + " character prompt budget; disable another skill first.");
            }

            var now = DateTimeOffset.UtcNow;
            var profile = new ArtasSkillProfile(NewId(skills), normalizedName, normalizedContent, true, now, now);
            skills.Add(profile);
            await SaveUnsafeAsync(skills, cancellationToken).ConfigureAwait(false);
            return new ArtasSkillMutationResult(true, "Skill '" + normalizedName + "' imported and enabled for general chat.", profile);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ArtasSkillMutationResult> UpdateAsync(string id, string name, string content, CancellationToken cancellationToken)
    {
        var normalizedId = (id ?? string.Empty).Trim();
        if (!IsValidId(normalizedId))
        {
            return new ArtasSkillMutationResult(false, "Skill id must be one exact bounded library id.");
        }

        if (!TryNormalizeName(name, out var normalizedName, out var nameError))
        {
            return new ArtasSkillMutationResult(false, nameError!);
        }

        if (!TryNormalizeContent(content, out var normalizedContent, out var contentError))
        {
            return new ArtasSkillMutationResult(false, contentError!);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skills = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var index = skills.FindIndex(skill => string.Equals(skill.Id, normalizedId, StringComparison.Ordinal));
            if (index < 0)
            {
                return new ArtasSkillMutationResult(false, "No skill with this exact id is in the library.");
            }

            if (skills.Any(skill => !string.Equals(skill.Id, normalizedId, StringComparison.Ordinal) && string.Equals(skill.Name, normalizedName, StringComparison.OrdinalIgnoreCase)))
            {
                return new ArtasSkillMutationResult(false, "A different skill with this name already exists.");
            }

            var current = skills[index];
            var otherEnabledChars = skills.Where(skill => skill.Enabled && !string.Equals(skill.Id, normalizedId, StringComparison.Ordinal)).Sum(skill => skill.Content.Length);
            if (current.Enabled && otherEnabledChars + normalizedContent.Length > MaxEnabledChars)
            {
                return new ArtasSkillMutationResult(false, "Enabled skill instructions would exceed the bounded " + MaxEnabledChars + " character prompt budget; disable another skill first.");
            }

            var updated = current with { Name = normalizedName, Content = normalizedContent, UpdatedUtc = DateTimeOffset.UtcNow };
            skills[index] = updated;
            await SaveUnsafeAsync(skills, cancellationToken).ConfigureAwait(false);
            return new ArtasSkillMutationResult(true, "Skill '" + normalizedName + "' updated.", updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ArtasSkillMutationResult> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken)
    {
        var normalizedId = (id ?? string.Empty).Trim();
        if (!IsValidId(normalizedId))
        {
            return new ArtasSkillMutationResult(false, "Skill id must be one exact bounded library id.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skills = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var index = skills.FindIndex(skill => string.Equals(skill.Id, normalizedId, StringComparison.Ordinal));
            if (index < 0)
            {
                return new ArtasSkillMutationResult(false, "No skill with this exact id is in the library.");
            }

            var current = skills[index];
            if (enabled && !current.Enabled && EnabledContentChars(skills) + current.Content.Length > MaxEnabledChars)
            {
                return new ArtasSkillMutationResult(false, "Enabled skill instructions would exceed the bounded " + MaxEnabledChars + " character prompt budget; disable another skill first.");
            }

            var updated = current with { Enabled = enabled, UpdatedUtc = DateTimeOffset.UtcNow };
            skills[index] = updated;
            await SaveUnsafeAsync(skills, cancellationToken).ConfigureAwait(false);
            return new ArtasSkillMutationResult(true, "Skill '" + current.Name + (enabled ? "' enabled." : "' disabled."), updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ArtasSkillMutationResult> RemoveAsync(string id, CancellationToken cancellationToken)
    {
        var normalizedId = (id ?? string.Empty).Trim();
        if (!IsValidId(normalizedId))
        {
            return new ArtasSkillMutationResult(false, "Skill id must be one exact bounded library id.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var skills = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var profile = skills.FirstOrDefault(skill => string.Equals(skill.Id, normalizedId, StringComparison.Ordinal));
            if (profile is null)
            {
                return new ArtasSkillMutationResult(false, "No skill with this exact id is in the library.");
            }

            skills.Remove(profile);
            await SaveUnsafeAsync(skills, cancellationToken).ConfigureAwait(false);
            return new ArtasSkillMutationResult(true, "Skill '" + profile.Name + "' removed from the local library.", profile);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<ArtasSkillProfile>> LoadUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(StorePath))
        {
            return [];
        }

        if (File.ResolveLinkTarget(StorePath, returnFinalTarget: false) is not null)
        {
            throw Invalid("Skill library must be a regular file, not a link.");
        }

        if (new FileInfo(StorePath).Length > MaxStoreBytes)
        {
            throw Invalid("Skill library exceeds the bounded 1 MiB size.");
        }


        JsonNode? root;
        try
        {
            root = JsonNode.Parse(await File.ReadAllTextAsync(StorePath, cancellationToken).ConfigureAwait(false));
        }
        catch (JsonException ex)
        {
            throw Invalid("Skill library is not valid JSON: " + ex.Message);
        }

        if (root is not JsonObject obj || obj.Count != 2 || ReadInt(obj, "schema_version") != 1 || obj["skills"] is not JsonArray array || array.Count > MaxSkills)
        {
            throw Invalid("Skill library must contain schema_version 1 and a bounded skills array.");
        }

        var skills = new List<ArtasSkillProfile>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonObject skillObject || skillObject.Count != 6)
            {
                throw Invalid("Every skill entry must be one strict object.");
            }

            var profile = new ArtasSkillProfile(
                ReadString(skillObject, "id"),
                ReadString(skillObject, "name"),
                ReadString(skillObject, "content"),
                ReadBool(skillObject, "enabled"),
                ReadTimestamp(skillObject, "created_utc"),
                ReadTimestamp(skillObject, "updated_utc"));
            ValidateProfile(profile);
            if (skills.Any(existing => string.Equals(existing.Id, profile.Id, StringComparison.Ordinal) || string.Equals(existing.Name, profile.Name, StringComparison.OrdinalIgnoreCase)))
            {
                throw Invalid("Duplicate skill id or name in the library.");
            }

            skills.Add(profile);
        }

        if (EnabledContentChars(skills) > MaxEnabledChars)
        {
            throw Invalid("Enabled skill instructions exceed the bounded prompt budget.");
        }

        return skills;
    }

    private async Task SaveUnsafeAsync(IReadOnlyList<ArtasSkillProfile> skills, CancellationToken cancellationToken)
    {
        var root = new JsonObject
        {
            ["schema_version"] = 1,
            ["skills"] = new JsonArray(skills.Select(skill => (JsonNode?)new JsonObject
            {
                ["id"] = skill.Id,
                ["name"] = skill.Name,
                ["content"] = skill.Content,
                ["enabled"] = skill.Enabled,
                ["created_utc"] = skill.CreatedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["updated_utc"] = skill.UpdatedUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            }).ToArray()),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        var staged = StorePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(staged, root.ToJsonString(WriteOptions) + "\n", cancellationToken).ConfigureAwait(false);

            File.Move(staged, StorePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    private static void ValidateProfile(ArtasSkillProfile profile)
    {
        if (!IsValidId(profile.Id) || !TryNormalizeName(profile.Name, out var name, out _) || name != profile.Name
            || !TryNormalizeContent(profile.Content, out var content, out _) || content != profile.Content
            || profile.CreatedUtc == DateTimeOffset.MinValue || profile.UpdatedUtc == DateTimeOffset.MinValue || profile.UpdatedUtc < profile.CreatedUtc)
        {
            throw Invalid("Skill metadata is incomplete or outside bounded limits.");
        }
    }

    private static bool TryNormalizeName(string? input, out string name, out string? error)
    {
        name = (input ?? string.Empty).Trim();
        if (name.Length is 0 or > MaxNameChars || name.Any(char.IsControl))
        {
            error = "Skill name must be 1–" + MaxNameChars + " visible characters.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryNormalizeContent(string? input, out string content, out string? error)
    {
        content = (input ?? string.Empty).Trim();
        if (content.Length is 0 or > MaxSkillChars || content.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t'))
        {
            error = "Skill Markdown must be 1–" + MaxSkillChars + " characters without unsupported control characters.";
            return false;
        }

        error = null;
        return true;
    }

    private static int EnabledContentChars(IEnumerable<ArtasSkillProfile> skills) => skills.Where(skill => skill.Enabled).Sum(skill => skill.Content.Length);

    private static string NewId(IEnumerable<ArtasSkillProfile> skills)
    {
        var existing = skills.Select(skill => skill.Id).ToHashSet(StringComparer.Ordinal);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var id = "skill-" + Guid.NewGuid().ToString("N")[..12];
            if (existing.Add(id))
            {
                return id;
            }
        }

        throw Invalid("Could not allocate a bounded unique skill id.");
    }

    private static bool IsValidId(string id) =>
        id.Length is >= 1 and <= 64
        && char.IsAsciiLetter(id[0])
        && id.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character is '-' or '_');

    private static string ReadString(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            throw Invalid("Skill field '" + name + "' must be a string.");
        }

        return text;
    }

    private static bool ReadBool(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value || !value.TryGetValue<bool>(out var boolean))
        {
            throw Invalid("Skill field '" + name + "' must be a boolean.");
        }

        return boolean;
    }

    private static int ReadInt(JsonObject obj, string name)
    {
        if (obj[name] is not JsonValue value || !value.TryGetValue<int>(out var integer))
        {
            throw Invalid("Skill field '" + name + "' must be an integer.");
        }

        return integer;
    }

    private static DateTimeOffset ReadTimestamp(JsonObject obj, string name)
    {
        var text = ReadString(obj, name);
        return DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var value)
            ? value
            : throw Invalid("Skill field '" + name + "' must be a round-trip UTC timestamp.");
    }

    private static ArtasException Invalid(string message) => new(ArtasErrorCode.InvalidInput, message);
}
