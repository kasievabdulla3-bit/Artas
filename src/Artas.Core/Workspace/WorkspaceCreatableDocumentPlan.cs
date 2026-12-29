namespace Artas.Core.Workspace;

public sealed record WorkspaceCreatableDocumentPlan(string RelativePath, IReadOnlyList<string> MissingParentDirectories);
