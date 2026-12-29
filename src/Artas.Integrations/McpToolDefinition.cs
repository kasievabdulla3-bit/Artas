namespace Artas.Integrations;

internal sealed record McpToolDefinition(string Name, string? Description, string? InputSchemaJson, bool ReadOnly = false);
