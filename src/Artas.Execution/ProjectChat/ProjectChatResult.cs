namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatResult(
    string AssistantText,
    ProjectEditProposal? Proposal,
    bool UsedExternalProvider,
    string ModelId,
    int TotalTokens,
    decimal EstimatedCostUsd,
    int PrivacyRedactions,
    bool PrivacyMinimized,
    string ConversationId);
