using System.Text.Json.Nodes;

namespace Artas.Core.Configuration;

public sealed record ConfigValidationResult(JsonObject Settings, IReadOnlyList<string> Warnings);
