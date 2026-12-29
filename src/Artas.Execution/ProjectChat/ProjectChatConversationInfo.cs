namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatConversationInfo(
    string Id,
    string Title,
    int MessageCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityUtc,
    bool MemoryOnly);
