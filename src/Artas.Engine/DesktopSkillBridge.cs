using System.Text.Json;
using Artas.Core.Skills;
using Artas.Infrastructure.Skills;

namespace Artas.Engine;

internal sealed class DesktopSkillBridge(IArtasSkillLibrary? library)
{
    public object Capability() => new
    {
        available = library is not null,
        persistentMarkdownSkills = library is not null,
        maxSkills = JsonArtasSkillLibrary.MaxSkills,
        maxSkillChars = JsonArtasSkillLibrary.MaxSkillChars,
        maxEnabledChars = JsonArtasSkillLibrary.MaxEnabledChars,
        importedSkillsEnabledByDefault = true,
        appliesToGeneralChat = library is not null,
        appliesToProjectChat = false,
        appliesToAutonomousPlanner = false,
        oneOffSkillAttachmentsStillSupported = true,
        executablePlugins = false,
        mcpServersAreExecutablePluginBoundary = true,
        plaintextLocalStorage = true,
        encryptedAtRest = false,
        windowsOwnerAclExplicitlyHardened = false,
    };

    public async Task<object> ListAsync()
    {
        Require();
        var skills = await library!.ListAsync(CancellationToken.None).ConfigureAwait(true);
        return new
        {
            skills = skills.Select(ToJson).ToArray(),
            enabledCount = skills.Count(skill => skill.Enabled),
            enabledChars = skills.Where(skill => skill.Enabled).Sum(skill => skill.Content.Length),
        };
    }

    public async Task<object> ImportAsync(JsonElement data)
    {
        Require();
        var result = await library!.ImportAsync(RequiredText(data, "name"), RequiredText(data, "value"), CancellationToken.None).ConfigureAwait(true);
        return new { result.Success, result.Message, skill = result.Profile is null ? null : ToJson(result.Profile) };
    }

    public async Task<object> UpdateAsync(JsonElement data)
    {
        Require();
        var result = await library!.UpdateAsync(RequiredText(data, "id"), RequiredText(data, "name"), RequiredText(data, "value"), CancellationToken.None).ConfigureAwait(true);
        return new { result.Success, result.Message, skill = result.Profile is null ? null : ToJson(result.Profile) };
    }

    public async Task<object> SetEnabledAsync(JsonElement data)
    {
        Require();
        if (!data.TryGetProperty("enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidOperationException("skills.enable requires boolean enabled.");
        }

        var result = await library!.SetEnabledAsync(RequiredText(data, "id"), enabled.GetBoolean(), CancellationToken.None).ConfigureAwait(true);
        return new { result.Success, result.Message, skill = result.Profile is null ? null : ToJson(result.Profile) };
    }

    public async Task<object> RemoveAsync(JsonElement data)
    {
        Require();
        var result = await library!.RemoveAsync(RequiredText(data, "id"), CancellationToken.None).ConfigureAwait(true);
        return new { result.Success, result.Message, removedId = result.Profile?.Id };
    }

    private static object ToJson(ArtasSkillProfile skill) => new
    {
        skill.Id,
        skill.Name,
        skill.Content,
        skill.Enabled,
        skill.CreatedUtc,
        skill.UpdatedUtc,
        contentChars = skill.Content.Length,
    };

    private void Require()
    {
        if (library is null)
        {
            throw new InvalidOperationException("Skill library backend is unavailable.");
        }
    }

    private static string RequiredText(JsonElement data, string key)
    {
        if (!data.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("Missing required string " + key + ".");
        }

        return value.GetString() ?? string.Empty;
    }
}
