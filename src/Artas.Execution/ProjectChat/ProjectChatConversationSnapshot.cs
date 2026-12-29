namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatConversationSnapshot(
    string Id,
    string Title,
    IReadOnlyList<ProjectChatConversationMessage> Messages,
    int OmittedOlderMessages,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityUtc,
    bool MemoryOnly);
