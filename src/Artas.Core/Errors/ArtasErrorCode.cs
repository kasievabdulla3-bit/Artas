namespace Artas.Core.Errors;

public enum ArtasErrorCode
{
    Unknown,
    InvalidInput,
    TrustedRootInvalid,
    PathOutsideTrustedRoot,
    PathUsesUnsafeLink,
    ProtectedPath,
    FileConflict,
    FileTooLarge,
    CommandBlocked,
    ConfirmationRequired,
    CapabilityUnavailable,
    PrivacyBlocked,
    OperationCancelled,
    UndoMetadataInvalid,
    BackupMetadataInvalid,
}
