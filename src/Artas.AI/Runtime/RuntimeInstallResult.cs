namespace Artas.AI.Runtime;

public sealed record RuntimeInstallResult(bool Success, bool Skipped, string Message, string? Path);
