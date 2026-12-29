namespace Artas.Core.Skills;

public interface IArtasSkillLibrary
{
    string StorePath { get; }

    Task<IReadOnlyList<ArtasSkillProfile>> ListAsync(CancellationToken cancellationToken);

    Task<ArtasSkillMutationResult> ImportAsync(string name, string content, CancellationToken cancellationToken);

    Task<ArtasSkillMutationResult> UpdateAsync(string id, string name, string content, CancellationToken cancellationToken);

    Task<ArtasSkillMutationResult> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken);

    Task<ArtasSkillMutationResult> RemoveAsync(string id, CancellationToken cancellationToken);
}
