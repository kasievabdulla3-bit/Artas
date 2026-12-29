using System.Security.Cryptography;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;
using Artas.Infrastructure.Files;

namespace Artas.Execution.Tools;

public sealed class RestoreDocumentBackupToolAction : TrustedFileToolAction
{
    private const long MaxBackupBytes = 100L * 1024 * 1024;
    private static readonly HashSet<string> RestorableSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".txt", ".md", ".markdown", ".json", ".csv", ".tsv", ".xml", ".yaml", ".yml",
        ".toml", ".ini", ".cfg", ".log", ".html", ".htm", ".css", ".js", ".py", ".svg",
        ".docx", ".pptx", ".xlsx", ".pdf",
    };

    public override ToolDefinition Definition { get; } = new("restore_document_backup", "Restore the newest verified local backup of a document while preserving the current state first.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var context = await ResolveBackupAsync(request, cancellationToken).ConfigureAwait(false);
        if (context.Error is not null)
        {
            return ToolValidationResult.Blocked(context.Error, context.FullPath);
        }

        var created = DateTimeOffset.FromUnixTimeMilliseconds(context.Verified!.Entry.CreatedUnixMilliseconds).ToLocalTime();
        var fingerprint = OperationFingerprint(
            ExistingPathFingerprint(context.FullPath!),
            context.FullPath,
            context.Verified.Entry.Id,
            context.Verified.Entry.Sha256,
            context.Verified.Entry.Size,
            OptionalString(request, "backup_id"));
        return ToolValidationResult.RequiresConfirmation(
            $"Restore backup from {created:yyyy-MM-dd HH:mm:ss}? The current file state will be saved as a new local backup first.",
            context.FullPath!,
            fingerprint);
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var context = await ResolveBackupAsync(request, cancellationToken).ConfigureAwait(false);
        if (context.Error is not null)
        {
            return ToolExecutionResult.Blocked(context.Error);
        }

        var target = context.FullPath!;
        var verified = context.Verified!;
        var targetStateBefore = ExistingPathFingerprint(target);
        var existed = File.Exists(target);
        var parent = Path.GetDirectoryName(target)!;
        var staged = Path.Combine(parent, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.restore-tmp");
        try
        {
            await CopyVerifiedBackupAsync(verified.FullPath, staged, verified.Entry.Sha256, cancellationToken).ConfigureAwait(false);
            if (existed)
            {
                await TrustedBackupCatalog.CreateBackupAsync(request.TrustedRoot!, TrustedBackupCatalog.NormalizeRelativePath(request.TrustedRoot!, target), "pre-restore", cancellationToken).ConfigureAwait(false);
            }

            if (ExistingPathFingerprint(target) != targetStateBefore)
            {
                return ToolExecutionResult.Failed("Target file changed while restoration was being prepared; staged content was discarded.");
            }


            cancellationToken.ThrowIfCancellationRequested();
            if (existed)
            {
                File.Replace(staged, target, null);
            }
            else
            {
                File.Move(staged, target, overwrite: false);
            }

            var finalHash = await TrustedBackupCatalog.HashFileAsync(target, MaxBackupBytes, CancellationToken.None).ConfigureAwait(false);
            if (!finalHash.Equals(verified.Entry.Sha256, StringComparison.Ordinal))
            {
                return ToolExecutionResult.Failed("Restoration could not be byte-verified after publication; the pre-restore state was still preserved in local backups.");
            }

            var created = DateTimeOffset.FromUnixTimeMilliseconds(verified.Entry.CreatedUnixMilliseconds).ToLocalTime();
            return ToolExecutionResult.Success(
                $"Restored backup from {created:yyyy-MM-dd HH:mm:ss}.",
                existed
                    ? "The previous current state was saved as a new local pre-restore backup before replacement."
                    : "The missing document was restored without overwriting another file.");
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    private static async Task<RestoreContext> ResolveBackupAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        var input = RequiredString(request, "path");
        string fullPath;
        try
        {
            fullPath = SafePathResolver.ResolveWithin(root, input, mustExist: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArtasException)
        {
            return new RestoreContext(null, null, ex.Message);
        }

        var relative = TrustedBackupCatalog.NormalizeRelativePath(root, fullPath);
        if (relative == ".artas" || relative.StartsWith(".artas/", StringComparison.Ordinal))
        {
            return new RestoreContext(fullPath, null, "Internal Artas backup state cannot be overwritten through document restore.");
        }

        if (!RestorableSuffixes.Contains(Path.GetExtension(fullPath)))
        {
            return new RestoreContext(fullPath, null, "Backup restore is limited to document, text and source file formats that Artas can edit safely.");
        }

        if (File.Exists(fullPath))
        {
            try
            {
                await TrustedBackupCatalog.RequireRegularFileAsync(fullPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArtasException)
            {
                return new RestoreContext(fullPath, null, "Restore target is not an ordinary safe file: " + ex.Message);
            }
        }
        else if (!Directory.Exists(Path.GetDirectoryName(fullPath)))
        {
            return new RestoreContext(fullPath, null, "The target parent folder is missing and will not be recreated automatically.");
        }

        var backupId = OptionalString(request, "backup_id");
        if (backupId.Length != 0 && backupId.Any(char.IsControl))
        {
            return new RestoreContext(fullPath, null, "Backup id must not contain control characters.");
        }

        TrustedBackupEntry? entry;
        try
        {
            entry = await TrustedBackupCatalog.FindLatestAsync(root, relative, backupId.Length == 0 ? null : backupId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArtasException)
        {
            return new RestoreContext(fullPath, null, ex.Message);
        }

        if (entry is null)
        {
            return new RestoreContext(fullPath, null, "No verified local backup exists for this exact document path.");
        }

        try
        {
            var verified = await TrustedBackupCatalog.VerifyAsync(root, entry, cancellationToken).ConfigureAwait(false);
            return new RestoreContext(fullPath, verified, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArtasException)
        {
            return new RestoreContext(fullPath, null, ex.Message);
        }
    }

    private static async Task CopyVerifiedBackupAsync(string source, string destination, string expectedSha256, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[1024 * 1024];
        var total = 0L;
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxBackupBytes)
            {
                throw new InvalidDataException("Backup expands beyond the safe restore limit while copying.");
            }

            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
        var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!actual.Equals(expectedSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Copied backup bytes do not match the verified backup hash.");
        }
    }

    private sealed record RestoreContext(string? FullPath, VerifiedTrustedBackup? Verified, string? Error);
}
