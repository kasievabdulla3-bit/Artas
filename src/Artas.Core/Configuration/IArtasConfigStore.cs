using System.Text.Json.Nodes;

namespace Artas.Core.Configuration;

public interface IArtasConfigStore
{
    Task<ArtasConfigLoadResult> LoadAsync(CancellationToken cancellationToken);

    Task SavePatchAsync(IReadOnlyDictionary<string, JsonNode?> patch, CancellationToken cancellationToken);
}
