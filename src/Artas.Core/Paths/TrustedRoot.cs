using Artas.Core.Errors;

namespace Artas.Core.Paths;

public sealed record TrustedRoot
{
    private TrustedRoot(string fullPath) => FullPath = fullPath;

    public string FullPath { get; }
    public string ArtifactScope { get; private init; } = "";
    public TrustedRoot ForConversation(string id) => this with { ArtifactScope = id };

    // Only desktop operator runs carry a set of independently validated locations.
    public IReadOnlyList<string>? OperatorFolders { get; private init; }

    public IReadOnlyList<string>? ChatFiles { get; private init; }
    public IReadOnlyList<string>? ImageUrls { get; private init; }
    public TrustedRoot ForOperator(IReadOnlyList<string> folders, IReadOnlyList<string>? chatFiles = null,
        IReadOnlyList<string>? imageUrls = null) =>
        this with { OperatorFolders = folders.ToArray(), ChatFiles = chatFiles?.ToArray(), ImageUrls = imageUrls?.ToArray() };

    public static TrustedRoot Create(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
        {
            throw new ArtasException(ArtasErrorCode.TrustedRootInvalid, "Trusted root path is empty or invalid.");
        }

        var fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath))
        {
            throw new ArtasException(ArtasErrorCode.TrustedRootInvalid, "Trusted root folder does not exist.", fullPath);
        }

        fullPath = ResolveFinalDirectoryLink(fullPath);
        var rootOfFilesystem = Path.GetPathRoot(fullPath);
        if (string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), rootOfFilesystem?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "A filesystem root cannot be used as a trusted project folder.", fullPath);
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && PathsEqual(fullPath, Path.GetFullPath(home)))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "The whole user profile cannot be used as a trusted project folder.", fullPath);
        }

        return new TrustedRoot(fullPath);
    }

    public static TrustedRoot CreateUserOperationRoot()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home) || !Directory.Exists(home))
        {
            throw new ArtasException(ArtasErrorCode.TrustedRootInvalid, "User profile folder is unavailable for file transfer metadata.");
        }

        return new TrustedRoot(ResolveFinalDirectoryLink(Path.GetFullPath(home)));
    }

    public static bool PathsEqual(string left, string right) =>
        string.Equals(NormalizeTrailing(left), NormalizeTrailing(right), PathComparison);

    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string NormalizeTrailing(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string ResolveFinalDirectoryLink(string path)
    {
        var current = path;
        for (var i = 0; i < 16; i++)
        {
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is null)
            {
                return Path.GetFullPath(current);
            }

            var target = info.ResolveLinkTarget(true);
            if (target is null)
            {
                return Path.GetFullPath(current);
            }

            current = target.FullName;
        }

        throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Trusted root contains a recursive directory link.", path);
    }
}
