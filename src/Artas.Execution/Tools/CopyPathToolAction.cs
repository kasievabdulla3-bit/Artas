using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CopyPathToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("copy_path", "Copy a file or folder inside the trusted project root without overwrite.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, source, target) = ResolveEndpoints(request, cancellationToken);
        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed($"{source} -> {target}");
        }

        var measure = FileTreeSafety.Measure(source, 1000, cancellationToken);
        var sourceFingerprint = FileTreeSafety.Fingerprint(source, 1000, cancellationToken);
        if (measure.Bytes > 512L * 1024 * 1024)
        {
            return ToolValidationResult.Blocked("Copy is too large for the bounded migration file tool.", source);
        }

        return ToolValidationResult.RequiresConfirmation($"Copy will create {measure.Entries} item(s), {measure.Bytes} byte(s), without overwriting existing targets.", $"{source} -> {target}", OperationFingerprint($"{sourceFingerprint}|{MissingTargetFingerprint(target)}", source, target), new ToolConfirmationFacts($"{source} -> {target}", [source, target], measure.Entries, measure.Bytes, false, true, "Копирование создаст новые элементы без overwrite.", "Отмена ничего не копирует; изменения ещё не выполнялись."));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (root, source, target) = ResolveEndpoints(request, cancellationToken);
        if (File.Exists(target) || Directory.Exists(target))
        {
            return ToolExecutionResult.Failed("Цель копирования уже существует; перезапись запрещена.", target);
        }

        var parent = Path.GetDirectoryName(target)!;
        var createdDirectories = Directory.Exists(parent) ? new List<string>() : MissingDirectoryChain(root, parent);
        var staging = Path.Combine(parent, ".artas-copy-" + Guid.NewGuid().ToString("N"));
        if (File.Exists(staging) || Directory.Exists(staging))
        {
            return ToolExecutionResult.Failed("Copy staging location unexpectedly exists; the copy was not started.", staging);
        }

        try
        {
            Directory.CreateDirectory(parent);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(source))
            {
                File.Copy(source, staging, overwrite: false);
                File.Move(staging, target, overwrite: false);
            }
            else
            {
                FileTreeSafety.EnsureNoReparsePoints(source, 1000, cancellationToken);
                await CopyDirectoryAsync(source, staging, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Move(staging, target);
            }
        }
        catch
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
            else if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            CleanupCreatedDirectories(createdDirectories);
            throw;
        }

        return ToolExecutionResult.Success($"Скопировано: {source} -> {target}");
    }

    internal static (TrustedRoot? Root, string Source, string Target) ResolveEndpoints(ToolExecutionRequest request, CancellationToken cancellationToken, bool scanReservedState = true)
    {
        var direct = request.Origin == ToolExecutionOrigin.DirectUser;
        var sourceInput = RequiredString(request, "source");
        var destinationInput = RequiredString(request, "destination");
        var source = ResolveUserPath(request, sourceInput, mustExist: true, allowAnySafeAbsolute: direct);
        var destination = ResolveUserPath(request, destinationInput, allowAnySafeAbsolute: direct);
        var root = TryOperationRoot(request, source, destination);
        if (root is null && !direct)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Copy/move for autonomous plans currently supports paths inside the selected project or the user profile.");
        }

        if (root is not null)
        {
            EnsureNotRoot(root, source);
        }

        var destinationMustBeDirectory = request.Intent.Arguments.TryGetValue("destination_is_directory", out var directoryFlag) && directoryFlag is bool flag && flag;
        if (destinationMustBeDirectory && !Directory.Exists(destination))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Destination folder does not exist; copying or moving into a missing folder was refused instead of treating it as a file path.", destination);
        }

        var target = Directory.Exists(destination) ? Path.Combine(destination, Path.GetFileName(source)) : destination;
        target = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (root is null)
        {
            target = UserFilePathResolver.ValidateSafeLocation(target, mustExist: false);
        }
        else
        {
            if (!UserFilePathResolver.IsInside(root.FullPath, target))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Copy or move destination leaves the validated user/project scope.", target);
            }

            EnsureNotRoot(root, target);
        }
        if (File.Exists(target) || Directory.Exists(target))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Destination already exists; overwrite is forbidden.", target);
        }

        if (Directory.Exists(source))
        {
            var containmentSource = source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var containmentTarget = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (containmentTarget.StartsWith(containmentSource + Path.DirectorySeparatorChar, TrustedRoot.PathComparison)
                || containmentTarget.StartsWith(containmentSource + Path.AltDirectorySeparatorChar, TrustedRoot.PathComparison))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Cannot copy or move a folder into itself.", target);
            }
        }

        if (scanReservedState)
        {
            ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(source, 1000, cancellationToken);
        }

        return (root, source, target);
    }

    private static TrustedRoot? TryOperationRoot(ToolExecutionRequest request, string source, string destination)
    {
        if (request.TrustedRoot is not null
            && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, source)
            && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, destination))
        {
            return request.TrustedRoot;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home)
            && UserFilePathResolver.IsInside(Path.GetFullPath(home), source)
            && UserFilePathResolver.IsInside(Path.GetFullPath(home), destination))
        {
            return TrustedRoot.CreateUserOperationRoot();
        }

        return null;
    }

    private static List<string> MissingDirectoryChain(TrustedRoot? root, string parent)
    {
        var result = new List<string>();
        var current = Path.GetFullPath(parent);
        var rootFullPath = root is null ? null : Path.GetFullPath(root.FullPath);
        while (!Directory.Exists(current))
        {
            if (rootFullPath is not null && (!IsWithin(current, rootFullPath) || string.Equals(current, rootFullPath, TrustedRoot.PathComparison)))
            {
                break;
            }

            result.Add(current);
            var next = Path.GetDirectoryName(current);
            if (next is null)
            {
                break;
            }

            current = next;
        }

        if (result.Count > 100)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Copy target would create too many directories for bounded copy staging.", parent);
        }

        return result;
    }

    private static bool IsWithin(string path, string ancestor)
    {
        var fullPath = Path.GetFullPath(path);
        var fullAncestor = Path.GetFullPath(ancestor);
        return string.Equals(fullPath, fullAncestor, TrustedRoot.PathComparison)
            || fullPath.StartsWith(fullAncestor.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, TrustedRoot.PathComparison);
    }

    private static void CleanupCreatedDirectories(IReadOnlyList<string> directories)
    {
        foreach (var directory in directories.OrderByDescending(static path => path.Length))
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static async Task CopyDirectoryAsync(string source, string target, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CopyDirectoryAsync(directory, Path.Combine(target, Path.GetFileName(directory)), cancellationToken).ConfigureAwait(false);
        }

        foreach (var file in Directory.EnumerateFiles(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destinationFile = Path.Combine(target, Path.GetFileName(file));
            File.Copy(file, destinationFile, overwrite: false);
            File.SetLastWriteTimeUtc(destinationFile, File.GetLastWriteTimeUtc(file));
        }
    }
}
