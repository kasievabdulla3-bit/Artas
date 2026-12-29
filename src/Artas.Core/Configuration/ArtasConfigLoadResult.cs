using System.Text.Json.Nodes;

namespace Artas.Core.Configuration;

public sealed record ArtasConfigLoadResult(
    ArtasConfigLoadStatus Status,
    JsonObject Settings,
    IReadOnlyList<string> Warnings);
