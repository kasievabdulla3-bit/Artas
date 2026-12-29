namespace Artas.Core.Workspace;

public sealed record WorkspaceDocument(
    string RelativePath,
    string Name,
    string Text,
    long Length,
    DateTimeOffset LastWriteTimeUtc,
    string ContentFingerprint,
    bool Editable,
    string EditReason);
