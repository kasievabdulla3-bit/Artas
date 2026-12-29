namespace Artas.Core.Workspace;

public sealed record WorkspaceScanResult(
    IReadOnlyList<WorkspaceEntry> Entries,
    int ScannedEntries,
    int SkippedEntries,
    bool Truncated,
    bool ReadError);
