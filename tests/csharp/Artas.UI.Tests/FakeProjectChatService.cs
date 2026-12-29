using Artas.Core.Paths;
using Artas.Execution.ProjectChat;

namespace Artas.UI.Tests;

internal sealed class FakeProjectChatService : IProjectChatService
{
    public int SendCount { get; private set; }
    public string? LastRootPath { get; private set; }
    public string? LastMessage { get; private set; }
    public string? LastConversationId { get; private set; }
    public IReadOnlyList<ProjectChatAttachment>? LastAttachments { get; private set; }
    public string? LastRecoveryFingerprint { get; private set; }

    public Task<ProjectChatResult> SendAsync(TrustedRoot root, string message, IReadOnlyList<ProjectChatAttachment> attachments, CancellationToken cancellationToken, string? conversationId = null)
    {
        SendCount++;
        LastRootPath = root.FullPath;
        LastMessage = message;
        LastConversationId = conversationId;
        LastAttachments = attachments.ToArray();
        return Task.FromResult(new ProjectChatResult("answer", null, false, "fake", 0, 0m, 0, false, conversationId ?? "created-conversation"));
    }

    public ProjectChatStorageState GetStorageState() => new(false, false, true, string.Empty);

    public Task<IReadOnlyList<ProjectChatConversationInfo>> ListConversationsAsync(TrustedRoot root, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProjectChatConversationInfo>>([]);

    public Task<ProjectChatConversationSnapshot> GetConversationAsync(TrustedRoot root, string conversationId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProjectChatConversationSnapshot(conversationId, "fake", [], 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, true));

    public Task<bool> RenameConversationAsync(TrustedRoot root, string conversationId, string title, CancellationToken cancellationToken) => Task.FromResult(true);

    public bool DeleteConversation(TrustedRoot root, string conversationId) => true;

    public Task<ProjectChatApplyResult> ApplyProposalAsync(TrustedRoot root, string proposalId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProjectChatApplyResult([]));

    public Task<ProjectChatApplyRecovery?> GetApplyRecoveryAsync(TrustedRoot root, CancellationToken cancellationToken) =>
        Task.FromResult<ProjectChatApplyRecovery?>(null);

    public Task<ProjectChatApplyRollbackResult> RollbackInterruptedApplyAsync(TrustedRoot root, string fingerprint, CancellationToken cancellationToken)
    {
        LastRecoveryFingerprint = fingerprint;
        return Task.FromResult(new ProjectChatApplyRollbackResult(true, true, [], null));
    }

    public Task<bool> AcknowledgeApplyRecoveryAsync(TrustedRoot root, string fingerprint, CancellationToken cancellationToken)
    {
        LastRecoveryFingerprint = "ack:" + fingerprint;
        return Task.FromResult(true);
    }

    public bool DiscardProposal(TrustedRoot root, string proposalId) => true;
}
