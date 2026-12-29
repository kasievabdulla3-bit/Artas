namespace Artas.Execution.ProjectChat;

public sealed record ProjectChatApplyJournalEntry(
    string Kind,
    string RelativePath,
    string? OriginalContentFingerprint,
    long? OriginalLength,
    long? OriginalLastWriteTimeUtcTicks,
    string? ProposedContentFingerprint,
    string? BackupId,
    string State,
    long? WrittenLength,
    long? WrittenLastWriteTimeUtcTicks,
    string? WrittenContentFingerprint);

public sealed record ProjectChatApplyJournal(
    int SchemaVersion,
    string Id,
    string ProposalId,
    string Status,
    long CreatedUnixMilliseconds,
    IReadOnlyList<ProjectChatApplyJournalEntry> Entries);
