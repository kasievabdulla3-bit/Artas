using System.Security.Cryptography;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public abstract class TrustedFileToolAction : IToolAction
{
    protected const long MaxTextBytes = 1024 * 1024;

    public abstract ToolDefinition Definition { get; }

    public abstract Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    public abstract Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    protected static TrustedRoot RequireRoot(ToolExecutionRequest request) =>
        request.TrustedRoot ?? throw new ArtasException(ArtasErrorCode.TrustedRootInvalid, "Действие с файлом требует явно указанной доверенной папки проекта.");

    protected static string ResolveUserPath(ToolExecutionRequest request, string input, bool mustExist = false, bool allowReservedArtasState = false, bool allowAnySafeAbsolute = false) =>
        UserFilePathResolver.Resolve(
            request.TrustedRoot,
            input,
            mustExist,
            allowReservedArtasState,
            allowAnySafeAbsolute || request.Origin == ToolExecutionOrigin.DirectUser);

    protected static string ResolveOpenPath(ToolExecutionRequest request, string input)
    {
        if (request.TrustedRoot?.OperatorFolders is null && request.Origin == ToolExecutionOrigin.DirectUser && Path.IsPathRooted(input))
        {
            return PathLinkResolver.ResolveExistingLinks(input)
                ?? throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Path crosses an unsafe or unresolved link.", input);
        }

        return ResolveUserPath(request, input, allowAnySafeAbsolute: request.Origin == ToolExecutionOrigin.DirectUser);
    }

    protected static (TrustedRoot Root, string RelativePath) ResolveTextFileScope(ToolExecutionRequest request, string input, bool mustExist = false)
    {
        var fullPath = ResolveUserPath(request, input, mustExist);
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            return (request.TrustedRoot, Path.GetRelativePath(request.TrustedRoot.FullPath, fullPath));
        }

        if (request.TrustedRoot?.OperatorFolders is { } folders)
        {
            foreach (var folder in folders)
                if (UserFilePathResolver.IsInside(folder, fullPath))
                    return (TrustedRoot.Create(folder), Path.GetRelativePath(folder, fullPath));
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && UserFilePathResolver.IsInside(home, fullPath))
        {
            var root = TrustedRoot.CreateUserOperationRoot();
            return (root, Path.GetRelativePath(root.FullPath, fullPath));
        }

        foreach (var key in new[] { "desktop", "documents", "downloads", "pictures", "videos", "music" })
        {
            if (KnownUserFolders.TryResolveKnownFolder(key, out var folder)
                && folder is not null
                && Directory.Exists(folder)
                && UserFilePathResolver.IsInside(folder, fullPath))
            {
                var root = TrustedRoot.Create(folder);
                return (root, Path.GetRelativePath(root.FullPath, fullPath));
            }
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser && Path.IsPathRooted(input))
        {
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                var root = TrustedRoot.Create(parent);
                return (root, Path.GetFileName(fullPath));
            }
        }

        throw new Artas.Core.Errors.ArtasException(Artas.Core.Errors.ArtasErrorCode.TrustedRootInvalid, "Text editing currently supports the selected project, user profile, known user folders and explicit direct-user paths.", fullPath);
    }

    protected static string RequiredString(ToolExecutionRequest request, string name)
    {
        if (!request.Intent.Arguments.TryGetValue(name, out var value) || value is not string text || string.IsNullOrWhiteSpace(text))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, $"File action is missing required argument '{name}'.");
        }

        return text;
    }

    protected static string OptionalString(ToolExecutionRequest request, string name, string fallback = "") =>
        request.Intent.Arguments.TryGetValue(name, out var value) && value is string text ? text : fallback;

    protected static bool OptionalBoolean(ToolExecutionRequest request, string name) =>
        request.Intent.Arguments.TryGetValue(name, out var value) && value is bool boolean && boolean;

    protected static string ExistingFileFingerprint(string fullPath)
    {
        var info = new FileInfo(fullPath);
        return $"file:{fullPath}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    protected static string MissingTargetFingerprint(string fullPath) => $"missing:{fullPath}";

    protected static bool PathOccupied(string fullPath)
    {
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            return true;
        }

        try
        {
            _ = File.GetAttributes(fullPath);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    protected static string ExistingPathFingerprint(string fullPath)
    {
        if (File.Exists(fullPath))
        {
            return ExistingFileFingerprint(fullPath);
        }

        if (Directory.Exists(fullPath))
        {
            return $"directory:{fullPath}";
        }

        return MissingTargetFingerprint(fullPath);
    }


    protected static bool ExistingAncestorHasReparse(string path, string stopAt)
    {
        var current = Path.GetDirectoryName(Path.GetFullPath(path));
        var boundary = Path.GetFullPath(stopAt);
        while (!string.IsNullOrEmpty(current))
        {
            if (TrustedRoot.PathsEqual(current, boundary))
            {
                return false;
            }

            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            var parent = Path.GetDirectoryName(current);
            if (parent is null || string.Equals(parent, current, StringComparison.Ordinal))
            {
                return false;
            }

            current = parent;
        }

        return false;
    }

    protected static void EnsureNotRoot(TrustedRoot root, string fullPath)
    {
        if (TrustedRoot.PathsEqual(root.FullPath, fullPath))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "The trusted project root itself cannot be mutated by this file action.", fullPath);
        }
    }

    protected static string OperationFingerprint(string targetState, params object?[] values)
    {
        var builder = new StringBuilder(targetState);
        foreach (var value in values)
        {
            builder.Append('|');
            switch (value)
            {
                case null:
                    builder.Append("null");
                    break;
                case string text:
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                    builder.Append("text:").Append(text.Length).Append(':').Append(hash);
                    break;
                case bool boolean:
                    builder.Append(boolean ? "true" : "false");
                    break;
                default:
                    builder.Append(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
                    break;
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    protected static Task<ToolValidationResult> Validation(ToolValidationResult result) => Task.FromResult(result);

    protected static Task<ToolExecutionResult> Result(ToolExecutionResult result) => Task.FromResult(result);
}
