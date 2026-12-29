using Artas.Core.Errors;

namespace Artas.Core.Paths;

public static class UserFilePathResolver
{
    private static readonly string[] UserFolderKeys = ["desktop", "documents", "downloads", "pictures", "videos", "music"];
    private static readonly string[] UnixSystemRoots = ["/etc", "/usr", "/bin", "/sbin", "/boot", "/proc", "/sys", "/dev", "/System"];

    public static string Resolve(TrustedRoot? trustedRoot, string input, bool mustExist = false, bool allowReservedArtasState = false, bool allowAnySafeAbsolute = false)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Contains('\0'))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Path is empty or invalid.");
        }

        if (trustedRoot?.OperatorFolders is { } folders)
        {
            var alias = KnownUserFolders.TryResolveAliasedPath(input, out var location);
            if (KnownUserFolders.IsAliasedPath(input) && location is null)
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Не удалось определить папку Windows.");
            var exact = Path.IsPathFullyQualified(input);
            var candidate = alias && location is not null ? location : exact ? input :
                SafePathResolver.ResolveWithin(trustedRoot, input, mustExist, allowReservedArtasState);
            var safe = ValidateSafeLocation(candidate, mustExist);
            foreach (var folder in folders)
            {
                if (!IsInside(folder, safe)) continue;
                var root = TrustedRoot.Create(folder);
                if (TrustedRoot.PathsEqual(root.FullPath, folder))
                    return SafePathResolver.ResolveWithin(root, safe, mustExist, allowReservedArtasState);
            }
            if (exact && !alias && allowAnySafeAbsolute && !ArtasReservedPathNames.ContainsReservedComponent(safe))
                return safe;
            throw new ArtasException(ArtasErrorCode.PathOutsideTrustedRoot,
                "Папка не разрешена. Добавьте её в «Директории» или укажите точный полный путь в сообщении.", safe);
        }

        if (KnownUserFolders.TryResolveAliasedPath(input, out var knownPath) && knownPath is not null)
        {
            return ValidateUserLocation(knownPath, mustExist);
        }

        if (KnownUserFolders.IsAliasedPath(input))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Known user folder could not be resolved safely.", input);
        }

        if (Path.IsPathRooted(input))
        {
            var absolute = Path.GetFullPath(input);
            if (trustedRoot is not null && IsInside(trustedRoot.FullPath, absolute))
            {
                return SafePathResolver.ResolveWithin(trustedRoot, input, mustExist, allowReservedArtasState);
            }

            return allowAnySafeAbsolute ? ValidateSafeLocation(absolute, mustExist) : ValidateUserLocation(absolute, mustExist);
        }

        if (trustedRoot is null)
        {
            if (KnownUserFolders.TryResolveKnownFolder("desktop", out var desktop) && desktop is not null)
            {
                return ValidateUserLocation(Path.GetFullPath(Path.Combine(desktop, input)), mustExist);
            }

            throw new ArtasException(ArtasErrorCode.TrustedRootInvalid, "Relative file paths need a selected project folder or a resolvable Desktop folder.");
        }

        return SafePathResolver.ResolveWithin(trustedRoot, input, mustExist, allowReservedArtasState);
    }

    public static bool IsInside(string directory, string candidate)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), Path.GetFullPath(candidate));
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    public static bool IsUserScopeRoot(string candidate)
    {
        var full = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && string.Equals(full, Path.GetFullPath(home).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), TrustedRoot.PathComparison))
        {
            return true;
        }

        foreach (var key in UserFolderKeys)
        {
            if (KnownUserFolders.TryResolveKnownFolder(key, out var folder) && folder is not null
                && string.Equals(full, Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), TrustedRoot.PathComparison))
            {
                return true;
            }
        }

        return false;
    }

    private static string ValidateUserLocation(string input, bool mustExist)
    {
        var resolved = ValidateSafeLocation(input, mustExist);
        if (!IsAllowedUserLocation(resolved))
        {
            throw new ArtasException(
                ArtasErrorCode.PathOutsideTrustedRoot,
                "Path is outside the user folders Artas may modify. Use Desktop, Documents, Downloads, another known user folder, or select the folder as the project folder.",
                resolved);
        }

        return resolved;
    }

    public static string ValidateSafeLocation(string input, bool mustExist)
    {
        var resolved = PathLinkResolver.ResolveExistingLinks(input)
            ?? throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Path crosses an unsafe or unresolved link.", input);
        EnsureNotProtectedSystemLocation(resolved);
        SensitivePathGuard.EnsureNotSensitive(resolved);
        if (mustExist && !File.Exists(resolved) && !Directory.Exists(resolved))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Path does not exist.", resolved);
        }

        return resolved;
    }

    private static bool IsAllowedUserLocation(string candidate)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && IsInside(home, candidate))
        {
            return true;
        }

        foreach (var key in UserFolderKeys)
        {
            if (KnownUserFolders.TryResolveKnownFolder(key, out var folder) && folder is not null && IsInside(folder, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnsureNotProtectedSystemLocation(string candidate)
    {
        if (OperatingSystem.IsWindows())
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            };
            if (roots.Any(root => !string.IsNullOrWhiteSpace(root) && IsInside(root, candidate)) || IsDriveRoot(candidate))
            {
                throw new ArtasException(ArtasErrorCode.ProtectedPath, "Windows system and program directories are protected from assistant file mutations.", candidate);
            }

            return;
        }

        if (IsDriveRoot(candidate) || UnixSystemRoots.Any(root => IsInside(root, candidate)))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "System directories are protected from assistant file mutations.", candidate);
        }
    }

    private static bool IsDriveRoot(string candidate)
    {
        var full = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !string.IsNullOrWhiteSpace(root) && string.Equals(full, root, TrustedRoot.PathComparison);
    }
}
