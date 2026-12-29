using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Artas.Core.Errors;
using Artas.Core.Paths;

namespace Artas.Infrastructure.Files;

public sealed record TrustedBackupEntry(
    string Id,
    string Target,
    string TargetKey,
    string Filename,
    long Size,
    long MtimeTicks,
    string Sha256,
    long CreatedUnixMilliseconds,
    string Kind);

public sealed record VerifiedTrustedBackup(TrustedBackupEntry Entry, string FullPath);

public static class TrustedBackupCatalog
{
    private const int SchemaVersion = 1;
    private const int MaxEntries = 80;
    private const int MaxPerTarget = 5;
    private const long MaxFileBytes = 100L * 1024 * 1024;
    private const long MaxTotalBytes = 500L * 1024 * 1024;
    private const int CopyBufferBytes = 1024 * 1024;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static async Task<TrustedBackupEntry> CreateBackupAsync(TrustedRoot root, string relativePath, string kind, CancellationToken cancellationToken)
    {
        var fullPath = SafePathResolver.ResolveWithin(root, relativePath, mustExist: true);
        var normalizedTarget = NormalizeRelativePath(root, fullPath);
        if (IsInternalPath(normalizedTarget))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Internal Artas backup state cannot itself be registered as a document backup.", fullPath);
        }

        await RequireRegularFileAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var before = new FileInfo(fullPath);
        before.Refresh();
        if (!before.Exists)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Backup source file is missing.", fullPath);
        }

        if (before.Length > MaxFileBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "File is larger than the 100 MiB local backup limit.", fullPath);
        }

        var backupRoot = EnsureBackupDirectory(root, create: true);

        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(backupRoot) ?? backupRoot);
            if (drive.AvailableFreeSpace < before.Length + 1024 * 1024)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Insufficient free space for a local document backup.", backupRoot);
            }
        }
        catch (ArgumentException)
        {
        }

        var backupId = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():x}-{Guid.NewGuid():N}";
        var safeName = SafeFilename(Path.GetFileName(fullPath));
        var filename = $"{backupId}-{safeName}.bak";
        var finalPath = Path.Combine(backupRoot, filename);
        var tempPath = finalPath + ".tmp";
        string digest;
        try
        {
            using (var source = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[CopyBufferBytes];
                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                destination.Flush(flushToDisk: true);
                digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }

            var after = new FileInfo(fullPath);
            after.Refresh();
            if (!after.Exists || after.Length != before.Length || after.LastWriteTimeUtc.Ticks != before.LastWriteTimeUtc.Ticks)
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "Source file changed while its backup was being created; the rewrite was not allowed to proceed.", fullPath);
            }


            File.Move(tempPath, finalPath, overwrite: false);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw;
        }

        var entry = new TrustedBackupEntry(
            backupId,
            normalizedTarget,
            TargetKey(normalizedTarget),
            filename,
            before.Length,
            before.LastWriteTimeUtc.Ticks,
            digest,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            string.IsNullOrWhiteSpace(kind) ? "document" : kind.Trim());
        try
        {
            await RegisterAsync(root, entry, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                File.Delete(finalPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }

        return entry;
    }

    public static async Task<TrustedBackupEntry?> FindLatestAsync(TrustedRoot root, string relativePath, string? backupId, CancellationToken cancellationToken)
    {
        var fullPath = SafePathResolver.ResolveWithin(root, relativePath, mustExist: false);
        var normalizedTarget = NormalizeRelativePath(root, fullPath);
        var key = TargetKey(normalizedTarget);
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await LoadEntriesAsync(root, cancellationToken).ConfigureAwait(false);
            return entries.Where(entry => entry.TargetKey == key)
                .Where(entry => string.IsNullOrEmpty(backupId) || entry.Id == backupId)
                .OrderByDescending(static entry => entry.CreatedUnixMilliseconds)
                .ThenByDescending(static entry => entry.Id, StringComparer.Ordinal)
                .FirstOrDefault();
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<VerifiedTrustedBackup> VerifyAsync(TrustedRoot root, TrustedBackupEntry entry, CancellationToken cancellationToken)
    {
        if (Path.GetFileName(entry.Filename) != entry.Filename || entry.Filename.Length is 0 or > 180)
        {
            throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Backup metadata contains an unsafe backup filename.");
        }

        var backupRoot = EnsureBackupDirectory(root, create: false);
        var fullPath = Path.GetFullPath(Path.Combine(backupRoot, entry.Filename));
        if (!TrustedRoot.PathsEqual(Path.GetDirectoryName(fullPath)!, backupRoot))
        {
            throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Backup file escapes the protected backup directory.");
        }

        await RequireRegularFileAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var info = new FileInfo(fullPath);
        info.Refresh();
        if (!info.Exists || info.Length != entry.Size || info.Length > MaxFileBytes)
        {
            throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Backup file is missing, resized, or beyond the safe backup limit.");
        }

        var actualHash = await HashFileAsync(fullPath, MaxFileBytes, cancellationToken).ConfigureAwait(false);
        if (!actualHash.Equals(entry.Sha256, StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Backup file hash no longer matches its local metadata; the backup is treated as corrupt evidence, not truth.");
        }

        return new VerifiedTrustedBackup(entry, fullPath);
    }

    public static Task RequireRegularFileAsync(string fullPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(fullPath) || (File.GetAttributes(fullPath) & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Expected an ordinary existing file.", fullPath);
        }

        return Task.CompletedTask;
    }

    public static async Task<string> HashFileAsync(string fullPath, long maxBytes, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[1024 * 1024];
        var total = 0L;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new ArtasException(ArtasErrorCode.FileTooLarge, "File exceeds the safe backup verification limit.", fullPath);
            }

            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static string NormalizeRelativePath(TrustedRoot root, string fullPath)
    {
        var relative = Path.GetRelativePath(root.FullPath, Path.GetFullPath(fullPath)).Replace(Path.DirectorySeparatorChar, '/');
        if (Path.AltDirectorySeparatorChar != Path.DirectorySeparatorChar)
        {
            relative = relative.Replace(Path.AltDirectorySeparatorChar, '/');
        }

        return relative;
    }

    public static string TargetKey(string normalizedRelativePath)
    {
        var normalized = OperatingSystem.IsWindows() ? normalizedRelativePath.ToUpperInvariant() : normalizedRelativePath;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant()[..24];
    }

    public static string BackupDirectory(TrustedRoot root) => Path.Combine(root.FullPath, ".artas", "backups");

    private static string EnsureBackupDirectory(TrustedRoot root, bool create)
    {
        var current = root.FullPath;
        foreach (var segment in new[] { ".artas", "backups" })
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                if (!create)
                {
                    continue;
                }

                Directory.CreateDirectory(current);
                attributes = File.GetAttributes(current);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Device) != 0)
            {
                throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Artas backup storage crosses a symlink/reparse point or device entry.");
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Artas backup path is occupied by a non-directory object.");
            }
        }

        return current;
    }

    private static async Task RegisterAsync(TrustedRoot root, TrustedBackupEntry entry, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var indexFingerprint = IndexFingerprint(root);
            var entries = await LoadEntriesAsync(root, cancellationToken).ConfigureAwait(false);
            var (retained, removed) = Prune(entries.Concat([entry]).ToList());
            if (!retained.Any(retainedEntry => retainedEntry.Id == entry.Id))
            {
                throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Backup retention could not retain the newly created backup safely.");
            }

            await SaveEntriesAsync(root, retained, indexFingerprint, cancellationToken).ConfigureAwait(false);
            foreach (var old in removed)
            {
                try
                {
                    File.Delete(Path.Combine(BackupDirectory(root), old.Filename));
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static (List<TrustedBackupEntry> Retained, List<TrustedBackupEntry> Removed) Prune(List<TrustedBackupEntry> entries)
    {
        var ordered = entries.OrderBy(static entry => entry.CreatedUnixMilliseconds).ThenBy(static entry => entry.Id, StringComparer.Ordinal).ToList();
        var keepIds = new HashSet<string>(StringComparer.Ordinal);
        var perTarget = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in ordered.AsEnumerable().Reverse())
        {
            var count = perTarget.TryGetValue(entry.TargetKey, out var existing) ? existing : 0;
            if (count < MaxPerTarget)
            {
                perTarget[entry.TargetKey] = count + 1;
                keepIds.Add(entry.Id);
            }
        }

        var retainedByTarget = ordered.Where(entry => keepIds.Contains(entry.Id)).ToList();
        var finalIds = new HashSet<string>(StringComparer.Ordinal);
        var total = 0L;
        foreach (var entry in retainedByTarget.AsEnumerable().Reverse())
        {
            if (finalIds.Count < MaxEntries && total + entry.Size <= MaxTotalBytes)
            {
                finalIds.Add(entry.Id);
                total += entry.Size;
            }
        }

        var final = retainedByTarget.Where(entry => finalIds.Contains(entry.Id)).ToList();
        var removed = entries.Where(entry => !finalIds.Contains(entry.Id)).ToList();
        return (final, removed);
    }

    private static async Task<List<TrustedBackupEntry>> LoadEntriesAsync(TrustedRoot root, CancellationToken cancellationToken)
    {
        EnsureBackupDirectory(root, create: false);
        var indexPath = IndexPath(root);
        if (!File.Exists(indexPath))
        {
            return [];
        }

        await RequireRegularFileAsync(indexPath, cancellationToken).ConfigureAwait(false);
        var info = new FileInfo(indexPath);
        if (info.Length > 1024 * 1024)
        {
            throw InvalidIndex("Backup index is too large to trust.");
        }

        string json;
        await using (var stream = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        BackupIndexDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<BackupIndexDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw InvalidIndex("Backup index is corrupt and will not be overwritten.", ex.Message, ex);
        }

        if (document is null || document.SchemaVersion != SchemaVersion || document.Entries is null || document.Entries.Count > MaxEntries * 2)
        {
            throw InvalidIndex("Backup index schema is unsupported or corrupt.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TrustedBackupEntry>();
        foreach (var raw in document.Entries)
        {
            if (!IsValidEntry(raw) || !ids.Add(raw.Id!))
            {
                throw InvalidIndex("Backup index contains invalid or duplicate entries.");
            }

            result.Add(new TrustedBackupEntry(raw.Id!, raw.Target!, raw.TargetKey!, raw.Filename!, raw.Size, raw.MtimeTicks, raw.Sha256!, raw.CreatedUnixMilliseconds, raw.Kind!));
        }

        return result;
    }

    private static bool IsValidEntry(BackupEntryDocument entry)
    {
        static bool SafeString(string? value, int maximum) => !string.IsNullOrEmpty(value) && value.Length <= maximum && !value.Any(char.IsControl);
        if (!SafeString(entry.Id, 100) || !SafeString(entry.Target, 1000) || !SafeString(entry.TargetKey, 24) || entry.TargetKey?.Length != 24
            || !SafeString(entry.Filename, 180) || Path.GetFileName(entry.Filename) != entry.Filename
            || !SafeString(entry.Sha256, 64) || entry.Sha256?.Length != 64 || entry.Sha256.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c))
            || !SafeString(entry.Kind, 60) || entry.Size < 0 || entry.Size > MaxFileBytes || entry.MtimeTicks < 0 || entry.CreatedUnixMilliseconds < 0)
        {
            return false;
        }

        if (entry.Target!.Contains('\\') || entry.Target[0] == '/' || entry.Target[^1] == '/' || entry.Target.Contains("//", StringComparison.Ordinal))
        {
            return false;
        }

        var target = entry.Target;
        return !Path.IsPathRooted(target)
            && target.Split('/', StringSplitOptions.RemoveEmptyEntries).All(static segment => segment is not "." and not "..")
            && entry.TargetKey == TargetKey(target);
    }

    private static async Task SaveEntriesAsync(TrustedRoot root, List<TrustedBackupEntry> entries, string expectedIndexFingerprint, CancellationToken cancellationToken)
    {
        var backupRoot = EnsureBackupDirectory(root, create: true);
        var document = new BackupIndexDocument
        {
            SchemaVersion = SchemaVersion,
            Entries = entries.Select(static entry => new BackupEntryDocument
            {
                Id = entry.Id,
                Target = entry.Target,
                TargetKey = entry.TargetKey,
                Filename = entry.Filename,
                Size = entry.Size,
                MtimeTicks = entry.MtimeTicks,
                Sha256 = entry.Sha256,
                CreatedUnixMilliseconds = entry.CreatedUnixMilliseconds,
                Kind = entry.Kind,
            }).ToList(),
        };
        var json = JsonSerializer.Serialize(document, JsonOptions);
        var indexPath = IndexPath(root);
        var tempPath = indexPath + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(json), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }


            if (IndexFingerprint(root) != expectedIndexFingerprint)
            {
                throw new ArtasException(ArtasErrorCode.BackupMetadataInvalid, "Backup index changed while a backup was being registered; it was not overwritten.");
            }

            File.Move(tempPath, indexPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static string SafeFilename(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            builder.Append(char.IsLetterOrDigit(character) || character is '_' or '.' or '-' ? character : '_');
        }

        var value = builder.ToString().TrimStart('.');
        return value.Length == 0 ? "document" : value.Length <= 80 ? value : value[^80..];
    }

    private static bool IsInternalPath(string normalizedTarget) => normalizedTarget == ".artas" || normalizedTarget.StartsWith(".artas/", StringComparison.Ordinal);

    private static string IndexFingerprint(TrustedRoot root)
    {
        var indexPath = IndexPath(root);
        if (!File.Exists(indexPath))
        {
            return "missing";
        }

        var info = new FileInfo(indexPath);
        return $"file:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    private static string IndexPath(TrustedRoot root) => Path.Combine(BackupDirectory(root), "backups.json");

    private static ArtasException InvalidIndex(string message, string? details = null, Exception? inner = null) => new(ArtasErrorCode.BackupMetadataInvalid, message, details, inner);

    private sealed class BackupIndexDocument
    {
        public int SchemaVersion { get; init; }
        public List<BackupEntryDocument>? Entries { get; init; }
    }

    private sealed class BackupEntryDocument
    {
        public string? Id { get; init; }
        public string? Target { get; init; }
        public string? TargetKey { get; init; }
        public string? Filename { get; init; }
        public long Size { get; init; }
        public long MtimeTicks { get; init; }
        public string? Sha256 { get; init; }
        public long CreatedUnixMilliseconds { get; init; }
        public string? Kind { get; init; }
    }
}
