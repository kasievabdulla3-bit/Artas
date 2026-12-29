using System.IO.Compression;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ExtractArchiveToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("extract_archive", "Safely extract a bounded ZIP archive in an allowed user location without overwrite.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (_, source, target) = ResolveEndpoints(request, validateTarget: true);
        var plan = ZipExtractionPlanner.Plan(source, cancellationToken);
        if (!HasEnoughFreeSpace(target, plan.TotalBytes, out var freeSpaceError))
        {
            return Validation(ToolValidationResult.Blocked(freeSpaceError!, target));
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return Validation(ToolValidationResult.Allowed($"{source} -> {target}"));
        }

        var directoryNote = plan.DirectoryCount > 0 ? $", {plan.DirectoryCount} directories" : string.Empty;
        return Validation(ToolValidationResult.RequiresConfirmation(
            $"Archive extraction will create {plan.FileCount} files{directoryNote} ({plan.TotalBytes} bytes) in one staging folder and publish them only after verification. Existing output is never overwritten.",
            $"{source} -> {target}",
            OperationFingerprint($"{ExistingFileFingerprint(source)}|{TargetStateFingerprint(target)}", source, target, plan.TotalBytes, plan.FileCount), new ToolConfirmationFacts($"{source} -> {target}", [source, target], plan.FileCount, plan.TotalBytes, false, true, "Содержимое архива будет проверено и опубликовано без overwrite.", "Отмена не распаковывает архив.")));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (_, source, target) = ResolveEndpoints(request, validateTarget: true);
        var plan = ZipExtractionPlanner.Plan(source, cancellationToken);
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".artas-extract-{Guid.NewGuid():N}");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ExtractToStagingAsync(source, plan, staging, cancellationToken).ConfigureAwait(false);
            VerifyStagingLayout(plan, staging);
            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: false);
            }

            Directory.Move(staging, target);
        }
        catch
        {
            TryDeleteStaging(staging);
            throw;
        }

        var displayTarget = ExternalTextSanitizer.SanitizeSingleLine(target, 240);
        return ToolExecutionResult.Success($"Extracted ZIP archive into: {displayTarget} ({plan.FileCount} files, {plan.TotalBytes} bytes). Existing output was not overwritten.");
    }

    internal static (TrustedRoot? Root, string Source, string Target) ResolveEndpoints(ToolExecutionRequest request, bool validateTarget)
    {
        var root = request.TrustedRoot;
        var direct = request.Origin == ToolExecutionOrigin.DirectUser;
        var source = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true, allowAnySafeAbsolute: direct);
        if (!File.Exists(source))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive path must be an existing file.", source);
        }

        var destination = OptionalString(request, "destination");
        var target = string.IsNullOrWhiteSpace(destination)
            ? Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(source) + "_extracted")
            : ResolveUserPath(request, destination, allowAnySafeAbsolute: direct);
        target = ResolveUserPath(request, target, allowAnySafeAbsolute: direct).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (root is not null && UserFilePathResolver.IsInside(root.FullPath, target))
        {
            EnsureNotRoot(root, target);
        }
        if (!validateTarget)
        {
            return (root, source, target);
        }

        if (File.Exists(target))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Extraction target is an existing file; overwrite is forbidden.", target);
        }

        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Extraction target folder is not empty; overwrite is forbidden.", target);
        }

        return (root, source, target);
    }

    private static async Task ExtractToStagingAsync(string source, ZipExtractionPlan plan, string staging, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(staging);

        using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var files = archive.Entries.Where(static entry => !entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\')).ToDictionary(static entry => entry.FullName, StringComparer.Ordinal);
        foreach (var entry in plan.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outputPath = SafeOutputPath(staging, entry.RelativePath);
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(outputPath);
                continue;
            }

            if (!files.TryGetValue(entry.ZipName, out var zipEntry))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "ZIP member disappeared while extraction was in progress; output was discarded.", entry.ZipName);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            await using (var input = zipEntry.Open())
            await using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await BoundedStreamCopy.CopyExactlyAsync(input, output, entry.Size, cancellationToken).ConfigureAwait(false);
            }

            if (new FileInfo(outputPath).Length != entry.Size)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Extracted member size did not match ZIP metadata; output was discarded.", entry.ZipName);
            }
        }
    }

    private static string SafeOutputPath(string staging, string relativePath)
    {
        var current = staging;
        foreach (var part in relativePath.Split('/'))
        {
            current = Path.Combine(current, part);
        }

        var full = Path.GetFullPath(current);
        var relative = Path.GetRelativePath(staging, full);
        if (relative == "." || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || relative.StartsWith("..\\", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive member path escaped the extraction staging folder.", relativePath);
        }

        return full;
    }

    private static void VerifyStagingLayout(ZipExtractionPlan plan, string staging)
    {
        var expectedFiles = new Dictionary<string, long>(StringComparer.Ordinal);
        var expectedDirectories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in plan.Entries)
        {
            var parts = entry.RelativePath.Split('/');
            for (var length = 1; length < parts.Length; length++)
            {
                expectedDirectories.Add(string.Join('/', parts.Take(length)));
            }

            if (entry.IsDirectory)
            {
                expectedDirectories.Add(entry.RelativePath);
            }
            else
            {
                expectedFiles[entry.RelativePath] = entry.Size;
            }
        }

        var actualFiles = new Dictionary<string, long>(StringComparer.Ordinal);
        var actualDirectories = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(staging);
        var count = 0;
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                count++;
                if (count > 10000)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Extraction staging contains unexpected extra entries; output was discarded.", staging);
                }

                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Extraction staging contains a link or reparse point; output was discarded.", child);
                }

                var relative = Path.GetRelativePath(staging, child).Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    actualDirectories.Add(relative);
                    pending.Push(child);
                }
                else
                {
                    actualFiles[relative] = new FileInfo(child).Length;
                }
            }
        }

        var filesMatch = actualFiles.Count == expectedFiles.Count && expectedFiles.All(pair => actualFiles.TryGetValue(pair.Key, out var size) && size == pair.Value);
        var directoriesMatch = actualDirectories.SetEquals(expectedDirectories);
        if (!filesMatch || !directoriesMatch)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Extraction staging verification failed; output was discarded before publication.", staging);
        }
    }

    private static string TargetStateFingerprint(string target)
    {
        if (Directory.Exists(target))
        {
            return "empty-directory:" + target;
        }

        return MissingTargetFingerprint(target);
    }

    private static bool HasEnoughFreeSpace(string target, long requiredBytes, out string? error)
    {
        error = null;
        if (requiredBytes <= 0)
        {
            return true;
        }

        try
        {
            var probe = Directory.Exists(target) ? target : Path.GetDirectoryName(target)!;
            while (!Directory.Exists(probe))
            {
                var parent = Path.GetDirectoryName(probe);
                if (parent is null || parent == probe)
                {
                    break;
                }

                probe = parent;
            }

            var available = new DriveInfo(probe).AvailableFreeSpace;
            if (requiredBytes + 1024 * 1024 > available)
            {
                error = $"Insufficient free space for extraction: about {requiredBytes} bytes required, {available} bytes available.";
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        return true;
    }

    private static void TryDeleteStaging(string staging)
    {
        try
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
