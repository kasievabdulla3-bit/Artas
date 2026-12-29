namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatApplyRecoveryEntry(
    string Kind,
    string RelativePath,
    string PersistedState,
    string CurrentState,
    bool CanRollback,
    string Diagnostic);

public sealed record ProjectChatApplyRecovery(
    string Id,
    string ProposalId,
    string Status,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<ProjectChatApplyRecoveryEntry> Entries,
    bool FullyApplied,
    bool FullyRolledBack,
    bool RequiresAttention,
    string Fingerprint,
    bool Corrupt = false,
    string Diagnostic = "");

public sealed record ProjectChatApplyRollbackResult(
    bool FullyRolledBack,
    bool Cleared,
    IReadOnlyList<string> Conflicts,
    ProjectChatApplyRecovery? Recovery);
