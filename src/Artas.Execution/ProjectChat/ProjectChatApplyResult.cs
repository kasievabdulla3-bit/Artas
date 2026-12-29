using Artas.Core.Workspace;

namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatApplyResult(IReadOnlyList<WorkspaceDocument> Files);
