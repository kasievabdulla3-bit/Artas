namespace Artas.Integrations.Contracts;

public sealed record McpServerConnectionTestResult(bool Success, int ToolCount, string Message);
