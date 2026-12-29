using Artas.Core.Paths;

namespace Artas.Execution.ProjectChat;

public interface IProjectChatService
{
    Task<ProjectChatResult> SendAsync(TrustedRoot root, string message, IReadOnlyList<ProjectChatAttachment> attachments, CancellationToken cancellationToken, string? conversationId = null);

    ProjectChatStorageState GetStorageState();

    Task<IReadOnlyList<ProjectChatConversationInfo>> ListConversationsAsync(TrustedRoot root, CancellationToken cancellationToken);

    Task<ProjectChatConversationSnapshot> GetConversationAsync(TrustedRoot root, string conversationId, CancellationToken cancellationToken);

    Task<bool> RenameConversationAsync(TrustedRoot root, string conversationId, string title, CancellationToken cancellationToken);

    bool DeleteConversation(TrustedRoot root, string conversationId);

    Task<ProjectChatApplyResult> ApplyProposalAsync(TrustedRoot root, string proposalId, CancellationToken cancellationToken);

    Task<ProjectChatApplyRecovery?> GetApplyRecoveryAsync(TrustedRoot root, CancellationToken cancellationToken);

    Task<ProjectChatApplyRollbackResult> RollbackInterruptedApplyAsync(TrustedRoot root, string fingerprint, CancellationToken cancellationToken);

    Task<bool> AcknowledgeApplyRecoveryAsync(TrustedRoot root, string fingerprint, CancellationToken cancellationToken);

    bool DiscardProposal(TrustedRoot root, string proposalId);
}
