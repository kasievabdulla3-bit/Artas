using Artas.Core.Paths;

namespace Artas.Core.Files;

public interface ISafeTextFileStore
{
    Task<TextFileSnapshot> ReadAsync(TrustedRoot root, string path, long maxBytes, CancellationToken cancellationToken);

    Task<TextFileSnapshot> ReadPrefixAsync(TrustedRoot root, string path, int maxChars, CancellationToken cancellationToken);


    Task<TextFileSnapshot> CreateAtomicallyAsync(
        TrustedRoot root,
        string path,
        string text,
        long maxBytes,
        CancellationToken cancellationToken);

    Task<TextFileSnapshot> WriteAtomicallyAsync(
        TrustedRoot root,
        string path,
        string text,
        long maxBytes,
        long? expectedLength,
        DateTimeOffset? expectedLastWriteTimeUtc,
        bool createBackup,
        CancellationToken cancellationToken,
        string? expectedContentFingerprint = null);
}
