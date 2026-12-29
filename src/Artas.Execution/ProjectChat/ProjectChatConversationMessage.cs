namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatConversationMessage(
    string Role,
    string Text,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<ProjectChatAttachment> Attachments,
    string? ProposalId);
