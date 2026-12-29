using Artas.Core.Errors;

namespace Artas.Core.Paths;

public static class SafePathResolver
{
    public static string ResolveWithin(TrustedRoot root, string input, bool mustExist = false, bool allowReservedArtasState = false)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (string.IsNullOrWhiteSpace(input) || input.Contains('\0'))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Path is empty or invalid.");
        }

        var candidate = Path.GetFullPath(Path.IsPathRooted(input) ? input : Path.Combine(root.FullPath, input));
        EnsureInside(root, candidate, input);
        EnsureNoUnsafeLink(root, candidate, input);
        SensitivePathGuard.EnsureNotSensitive(candidate);
        var relativePath = Path.GetRelativePath(root.FullPath, candidate);
        if (!allowReservedArtasState && ArtasReservedPathNames.ContainsReservedComponent(relativePath))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "Path uses reserved Artas recovery state and is blocked outside dedicated recovery tools.", candidate);
        }

        if (mustExist && !File.Exists(candidate) && !Directory.Exists(candidate))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Path does not exist.", candidate);
        }

        return candidate;
    }

    public static bool IsInside(TrustedRoot root, string candidate)
    {
        ArgumentNullException.ThrowIfNull(root);
        var fullCandidate = Path.GetFullPath(candidate);
        var relative = Path.GetRelativePath(root.FullPath, fullCandidate);
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    private static void EnsureInside(TrustedRoot root, string candidate, string originalInput)
    {
        if (!IsInside(root, candidate))
        {
            throw new ArtasException(
                ArtasErrorCode.PathOutsideTrustedRoot,
                "Path escapes the trusted project folder.",
                $"Input: {originalInput}; resolved: {candidate}; root: {root.FullPath}");
        }
    }

    private static void EnsureNoUnsafeLink(TrustedRoot root, string candidate, string originalInput)
    {
        var relative = Path.GetRelativePath(root.FullPath, candidate);
        if (relative == ".")
        {
            return;
        }

        var current = root.FullPath;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                continue;
            }

            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArtasException(
                    ArtasErrorCode.PathUsesUnsafeLink,
                    "Path crosses a symlink, junction or reparse point and is not allowed inside the trusted project folder.",
                    $"Input: {originalInput}; link: {current}");
            }
        }
    }
}
