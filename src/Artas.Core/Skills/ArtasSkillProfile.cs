namespace Artas.Core.Skills;

public sealed record ArtasSkillProfile(
    string Id,
    string Name,
    string Content,
    bool Enabled,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);
