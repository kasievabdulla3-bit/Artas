namespace Artas.Core.Skills;

public sealed record ArtasSkillMutationResult(bool Success, string Message, ArtasSkillProfile? Profile = null);
