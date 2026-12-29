namespace Artas.Execution.ProjectChat;

public sealed record ProjectEditFileChange(
    string RelativePath,
    string OriginalText,
    string ProposedText,
    long OriginalLength,
    DateTimeOffset OriginalLastWriteTimeUtc,
    string OriginalContentFingerprint,
    int ProposedChars);

public sealed record ProjectCreatedFileChange(
    string RelativePath,
    string Content,
    int ContentChars);

public sealed record ProjectCreatedDirectoryChange(string RelativePath);

public sealed record ProjectEditProposal(
    string Id,
    string Explanation,
    IReadOnlyList<ProjectEditFileChange> Files,
    IReadOnlyList<ProjectCreatedFileChange> CreatedFiles,
    IReadOnlyList<ProjectCreatedDirectoryChange> CreatedDirectories,
    DateTimeOffset CreatedAtUtc,
    string? ConversationId = null);
