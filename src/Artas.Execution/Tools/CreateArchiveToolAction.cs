using System.IO.Compression;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CreateArchiveToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("create_archive", "Create a bounded ZIP archive in an allowed user location without overwrite.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (_, source, target) = ResolveEndpoints(request, cancellationToken);
        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed($"{source} -> {target}");
        }

        var plan = await ArchiveSourceScanner.ScanAsync(source, cancellationToken).ConfigureAwait(false);
        var executableNote = plan.ContainsExecutable ? " The source contains executable or script content; archiving does not make it safe to run." : string.Empty;
        return ToolValidationResult.RequiresConfirmation(
            $"Archive creation will write {plan.Entries.Count} entries ({plan.FileCount} files, {plan.TotalBytes} bytes) into one new ZIP file. Existing targets are never overwritten.{executableNote}",
            $"{source} -> {target}",
            OperationFingerprint($"{plan.Fingerprint}|{MissingTargetFingerprint(target)}", source, target), new ToolConfirmationFacts($"{source} -> {target}", [source, target], plan.Entries.Count, plan.TotalBytes, false, true, "Будет создан новый ZIP-архив без overwrite.", "Отмена не создаёт архив."));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (_, source, target) = ResolveEndpoints(request, cancellationToken);
        var direct = request.Origin == ToolExecutionOrigin.DirectUser;
        var before = await ArchiveSourceScanner.ScanAsync(source, cancellationToken).ConfigureAwait(false);
        if (File.Exists(target) || Directory.Exists(target))
        {
            return ToolExecutionResult.Failed("Archive target already exists; overwrite is forbidden.", target);
        }

        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".artas-archive-{Guid.NewGuid():N}");
        try
        {
            await WriteArchiveAsync(before, staging, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!direct)
            {
                var after = await ArchiveSourceScanner.ScanAsync(source, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(before.Fingerprint, after.Fingerprint, StringComparison.Ordinal))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source changed while it was being archived; the incomplete archive was discarded.", source);
                }
            }

            File.Move(staging, target, overwrite: false);
        }
        catch
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }

            throw;
        }

        var displayTarget = ExternalTextSanitizer.SanitizeSingleLine(target, 240);
        var executableNote = before.ContainsExecutable ? " Executable/script content was packaged unchanged; do not treat the archive as safe to execute." : string.Empty;
        return ToolExecutionResult.Success($"Created ZIP archive: {displayTarget} ({before.Entries.Count} entries, {before.TotalBytes} source bytes).{executableNote}");
    }

    internal static (TrustedRoot? Root, string Source, string Target) ResolveEndpoints(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = request.TrustedRoot;
        var direct = request.Origin == ToolExecutionOrigin.DirectUser;
        var source = ResolveUserPath(request, RequiredString(request, "source"), mustExist: true, allowAnySafeAbsolute: direct).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (root is not null && UserFilePathResolver.IsInside(root.FullPath, source))
        {
            EnsureNotRoot(root, source);
        }

        var destination = OptionalString(request, "destination");
        string target;
        if (string.IsNullOrWhiteSpace(destination))
        {
            var directory = Directory.Exists(source) ? Path.GetDirectoryName(source)! : Path.GetDirectoryName(source)!;
            var stem = Directory.Exists(source) ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
            target = Path.Combine(directory, stem + ".zip");
        }
        else
        {
            target = ResolveUserPath(request, destination, allowAnySafeAbsolute: direct).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var extension = Path.GetExtension(target);
            if (extension.Length == 0)
            {
                target += ".zip";
            }
            else if (!string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Only .zip archives are supported; other archive formats are blocked.", target);
            }
        }

        target = ResolveUserPath(request, target, allowAnySafeAbsolute: direct);
        if (root is not null && UserFilePathResolver.IsInside(root.FullPath, target))
        {
            EnsureNotRoot(root, target);
        }
        if (File.Exists(target) || Directory.Exists(target))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive target already exists; overwrite is forbidden.", target);
        }

        if (Directory.Exists(source))
        {
            var relative = Path.GetRelativePath(source, target);
            if (relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative)))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Cannot create an archive inside the folder being archived.", target);
            }
        }

        ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(source, 1000, cancellationToken);
        return (root, source, target);
    }

    private static async Task WriteArchiveAsync(ArchiveSourcePlan plan, string staging, CancellationToken cancellationToken)
    {
        await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: false))
        {
            foreach (var entry in plan.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var zipEntry = archive.CreateEntry(entry.ArchiveName, CompressionLevel.Optimal);
                if (!entry.IsDirectory)
                {
                    zipEntry.LastWriteTime = new DateTimeOffset(entry.LastWriteTicks, TimeSpan.Zero);
                    await using var input = new FileStream(entry.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    await using var zipStream = zipEntry.Open();
                    await BoundedStreamCopy.CopyExactlyAsync(input, zipStream, entry.Size, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
