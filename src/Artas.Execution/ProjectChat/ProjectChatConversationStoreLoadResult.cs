namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatConversationStoreLoadResult(
    IReadOnlyList<ProjectChatStoredConversation> Conversations,
    bool Degraded,
    string Diagnostic);
