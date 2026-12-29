using Artas.Core.Paths;

namespace Artas.Core.Workspace;

public interface IWorkspaceService
{
    WorkspaceScanResult Scan(TrustedRoot root, CancellationToken cancellationToken);

    Task<WorkspaceDocument> OpenAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken);

    Task<WorkspaceDocument> SaveAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken);

    Task<WorkspaceDocument> SaveWithoutAdditionalBackupAsync(TrustedRoot root, string relativePath, string editedText, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken);

    string ValidateCreatableDocumentPath(TrustedRoot root, string relativePath);

    WorkspaceCreatableDocumentPlan ValidateCreatableDocumentPlan(TrustedRoot root, string relativePath);

    Task<string> CreateDirectoryAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken);

    Task DeleteDirectoryIfEmptyAsync(TrustedRoot root, string relativePath, CancellationToken cancellationToken);

    Task<WorkspaceDocument> CreateAsync(TrustedRoot root, string relativePath, string text, CancellationToken cancellationToken);

    Task DeleteIfUnchangedAsync(TrustedRoot root, string relativePath, long expectedLength, DateTimeOffset expectedLastWriteTimeUtc, string expectedContentFingerprint, CancellationToken cancellationToken);
}
