namespace Artas.Core.Workspace;

public sealed record WorkspaceEntry(string RelativePath, string Name, bool IsDirectory, long SizeBytes);
