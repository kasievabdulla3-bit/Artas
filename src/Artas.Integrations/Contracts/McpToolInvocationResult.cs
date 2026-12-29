namespace Artas.Integrations.Contracts;

public sealed record McpToolInvocationResult(bool Success, string Message, string? Text = null, bool IsError = false);
