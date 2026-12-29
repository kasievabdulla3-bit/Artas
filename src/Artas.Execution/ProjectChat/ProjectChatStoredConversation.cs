namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatStoredConversation(
    string Id,
    string Title,
    string RootPath,
    IReadOnlyList<ProjectChatConversationMessage> Messages,
    int OmittedOlderMessages,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityUtc);
