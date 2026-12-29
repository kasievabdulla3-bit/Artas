using System.Security.Cryptography;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Files;
using Artas.Core.Paths;

namespace Artas.Infrastructure.Files;

public sealed class SafeTextFileStore : ISafeTextFileStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    public async Task<TextFileSnapshot> ReadAsync(TrustedRoot root, string path, long maxBytes, CancellationToken cancellationToken)
    {
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: true);
        var info = new FileInfo(fullPath);
        if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Expected an existing text file.", fullPath);
        }

        if (info.Length > maxBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "File is too large for safe text editing.", $"{fullPath}: {info.Length} bytes");
        }

        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await RejectNonUtf8ByteOrderMarkAsync(stream, fullPath, cancellationToken).ConfigureAwait(false);
        var bytes = await ReadBytesBoundedAsync(stream, maxBytes, fullPath, cancellationToken).ConfigureAwait(false);
        string text;
        try
        {
            text = Utf8NoBom.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File is not valid UTF-8 text.", fullPath, ex);
        }

        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File contains NUL bytes and is not safe UTF-8 text for editing.", fullPath);
        }

        var refreshed = new FileInfo(fullPath);
        return new TextFileSnapshot(text, refreshed.Length, new DateTimeOffset(refreshed.LastWriteTimeUtc, TimeSpan.Zero), ContentFingerprint(text));
    }

    private static async Task<bool> RejectNonUtf8ByteOrderMarkAsync(FileStream stream, string fullPath, CancellationToken cancellationToken)
    {
        var prefix = new byte[4];
        var read = await stream.ReadAsync(prefix, cancellationToken).ConfigureAwait(false);
        stream.Position = 0;
        var utf16Or32LittleEndian = read >= 2 && prefix[0] == 0xFF && prefix[1] == 0xFE;
        var utf16BigEndian = read >= 2 && prefix[0] == 0xFE && prefix[1] == 0xFF;
        var utf32BigEndian = read >= 4 && prefix[0] == 0x00 && prefix[1] == 0x00 && prefix[2] == 0xFE && prefix[3] == 0xFF;
        if (utf16Or32LittleEndian || utf16BigEndian || utf32BigEndian)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File is not UTF-8; safe text editing refuses silent encoding conversion.", fullPath);
        }

        return read >= 3 && prefix[0] == 0xEF && prefix[1] == 0xBB && prefix[2] == 0xBF;
    }

    private static async Task<byte[]> ReadBytesBoundedAsync(FileStream stream, long maxBytes, string fullPath, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream((int)Math.Min(maxBytes, 81920));
        var buffer = new byte[81920];
        var total = 0L;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new ArtasException(ArtasErrorCode.FileTooLarge, "File is too large for safe text editing.", fullPath);
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }


    public async Task<TextFileSnapshot> ReadPrefixAsync(TrustedRoot root, string path, int maxChars, CancellationToken cancellationToken)
    {
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: true);
        var info = new FileInfo(fullPath);
        if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Expected an existing text file.", fullPath);
        }

        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hasUtf8ByteOrderMark = await RejectNonUtf8ByteOrderMarkAsync(stream, fullPath, cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true);
        var contentMaxChars = hasUtf8ByteOrderMark ? Math.Max(0, maxChars - 1) : maxChars;
        var buffer = new char[Math.Max(1, contentMaxChars)];
        var total = 0;
        try
        {
            while (total < contentMaxChars)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(total, contentMaxChars - total), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }
        }
        catch (DecoderFallbackException ex)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File is not valid UTF-8 text.", fullPath, ex);
        }

        var text = (hasUtf8ByteOrderMark ? "\ufeff" : string.Empty) + new string(buffer, 0, total);
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "File contains NUL bytes and is not safe UTF-8 text.", fullPath);
        }

        var refreshed = new FileInfo(fullPath);
        return new TextFileSnapshot(text, refreshed.Length, new DateTimeOffset(refreshed.LastWriteTimeUtc, TimeSpan.Zero), ContentFingerprint(text));
    }

    public async Task<TextFileSnapshot> CreateAtomicallyAsync(
        TrustedRoot root,
        string path,
        string text,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: false);
        var byteCount = Utf8NoBom.GetByteCount(text);
        if (byteCount > maxBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "Created text is too large to save safely.", $"{fullPath}: {byteCount} bytes");
        }

        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "NUL bytes cannot be written through safe text creation.", fullPath);
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Parent directory for safe text creation does not exist.", fullPath);
        }

        EnsureTargetAbsent(fullPath);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, text, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            EnsureTargetAbsent(fullPath);
            try
            {
                File.Move(tempPath, fullPath, overwrite: false);
            }
            catch (IOException ex) when (File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "Target file appeared while creating and was not overwritten.", fullPath, ex);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        var info = new FileInfo(fullPath);
        return new TextFileSnapshot(text, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), ContentFingerprint(text));

        static void EnsureTargetAbsent(string targetPath)
        {
            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "Target file already exists and was not overwritten.", targetPath);
            }
        }
    }

    public async Task<TextFileSnapshot> WriteAtomicallyAsync(
        TrustedRoot root,
        string path,
        string text,
        long maxBytes,
        long? expectedLength,
        DateTimeOffset? expectedLastWriteTimeUtc,
        bool createBackup,
        CancellationToken cancellationToken,
        string? expectedContentFingerprint = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: false);
        var byteCount = Utf8NoBom.GetByteCount(text);
        if (byteCount > maxBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "Edited text is too large to save safely.", $"{fullPath}: {byteCount} bytes");
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Target file has no parent directory.", fullPath);
        }

        Directory.CreateDirectory(directory);
        ValidateCurrentVersion(fullPath, maxBytes, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint);

        if (createBackup && File.Exists(fullPath))
        {
            await TrustedBackupCatalog.CreateBackupAsync(root, Path.GetRelativePath(root.FullPath, fullPath), "document", cancellationToken).ConfigureAwait(false);
        }

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, text, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            ValidateCurrentVersion(fullPath, maxBytes, expectedLength, expectedLastWriteTimeUtc, expectedContentFingerprint);

            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        var info = new FileInfo(fullPath);
        return new TextFileSnapshot(text, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), ContentFingerprint(text));
    }

    private static void ValidateCurrentVersion(string fullPath, long maxBytes, long? expectedLength, DateTimeOffset? expectedLastWriteTimeUtc, string? expectedContentFingerprint)
    {
        if (expectedLength is null && expectedLastWriteTimeUtc is null && expectedContentFingerprint is null)
        {
            return;
        }

        if (!File.Exists(fullPath))
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "File was deleted or moved while editing.", fullPath);
        }

        var info = new FileInfo(fullPath);
        var actualLastWrite = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        if (expectedLength is not null && info.Length != expectedLength.Value)
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "File changed while editing and was not overwritten.", $"{fullPath}: expected {expectedLength.Value} bytes, actual {info.Length} bytes");
        }

        if (expectedLastWriteTimeUtc is not null && actualLastWrite != expectedLastWriteTimeUtc.Value)
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "File changed while editing and was not overwritten.", $"{fullPath}: expected mtime {expectedLastWriteTimeUtc.Value:O}, actual {actualLastWrite:O}");
        }

        if (expectedContentFingerprint is not null)
        {
            var actualFingerprint = ReadFingerprintForValidation(fullPath, maxBytes);
            if (!string.Equals(actualFingerprint, expectedContentFingerprint, StringComparison.Ordinal))
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "File changed while editing and was not overwritten.", fullPath);
            }
        }
    }

    private static string ReadFingerprintForValidation(string fullPath, long maxBytes)
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        using var memory = new MemoryStream((int)Math.Min(maxBytes, 81920));
        var buffer = new byte[81920];
        var total = 0L;
        while (true)
        {
            var read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "File grew beyond the safe editing limit while editing and was not overwritten.", fullPath);
            }

            memory.Write(buffer, 0, read);
        }

        var bytes = memory.ToArray();
        var offset = 0;
        var utf16Or32LittleEndian = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;
        var utf16BigEndian = bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF;
        var utf32BigEndian = bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF;
        string text;
        try
        {
            if (utf16Or32LittleEndian || utf16BigEndian || utf32BigEndian)
            {
                throw new DecoderFallbackException();
            }

            text = Utf8NoBom.GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException ex)
        {
            throw new ArtasException(ArtasErrorCode.FileConflict, "File is no longer valid UTF-8 and was not overwritten.", fullPath, ex);
        }

        return ContentFingerprint(text);
    }

    private static string ContentFingerprint(string text) => Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(text))).ToLowerInvariant();

}
