namespace Artas.Execution.ProjectChat;

public static class ProjectChatLimits
{
    public const int MaxMessageChars = 2000;
    public const int MaxAttachments = 3;
    public const int MaxSelectionChars = 4000;
    public const int MaxFileContextChars = 8000;
    public const int MaxInlineFullFileChars = 2400;
    public const int MaxLargeFileExcerptChars = 2000;
    public const int MaxSelectionSupplementChars = 1200;
    public const int ExcerptRadiusChars = 450;
    public const int MaxAnswerChars = 4000;
    public const int MaxExplanationChars = 1000;
    public const int MaxStoredProposals = 20;
    public const int MaxConversations = 10;
    public const int MaxConversationMessages = 30;
    public const int MaxConversationHistoryChars = 4000;
    public const int MaxConversationTitleChars = 80;
    public static readonly TimeSpan ConversationLifetime = TimeSpan.FromHours(2);
    public const int MaxEditOperations = 8;
    public const int MaxTotalEditOperations = 16;
    public const int MaxCreatedDirectories = 6;
    public const int MaxOperationFindChars = 3000;
    public const int MaxOperationReplaceChars = 6000;
    public const int MaxTotalOperationChars = 12000;
    public static readonly TimeSpan ProposalLifetime = TimeSpan.FromMinutes(30);
}
