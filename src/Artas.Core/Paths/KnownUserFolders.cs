using Microsoft.Win32;

namespace Artas.Core.Paths;

public static class KnownUserFolders
{
    private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["desktop"] = "desktop",
        ["рабочий стол"] = "desktop",
        ["стол"] = "desktop",
        ["десктоп"] = "desktop",
        ["documents"] = "documents",
        ["документы"] = "documents",
        ["доки"] = "documents",
        ["мои документы"] = "documents",
        ["downloads"] = "downloads",
        ["загрузки"] = "downloads",
        ["скачки"] = "downloads",
        ["pictures"] = "pictures",
        ["картинки"] = "pictures",
        ["изображения"] = "pictures",
        ["фото"] = "pictures",
        ["videos"] = "videos",
        ["видео"] = "videos",
        ["music"] = "music",
        ["музыка"] = "music",
        ["музыку"] = "music",
    };

    private static readonly Dictionary<string, string> WindowsRegistryNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["desktop"] = "Desktop",
        ["documents"] = "Personal",
        ["pictures"] = "My Pictures",
        ["videos"] = "My Video",
        ["music"] = "My Music",
        ["downloads"] = "{374DE290-123F-4565-9164-39C4925E467B}",
    };

    private static readonly Dictionary<string, string> XdgKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["desktop"] = "XDG_DESKTOP_DIR",
        ["documents"] = "XDG_DOCUMENTS_DIR",
        ["downloads"] = "XDG_DOWNLOAD_DIR",
        ["pictures"] = "XDG_PICTURES_DIR",
        ["videos"] = "XDG_VIDEOS_DIR",
        ["music"] = "XDG_MUSIC_DIR",
    };

    private static readonly Dictionary<string, string> FallbackNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["desktop"] = "Desktop",
        ["documents"] = "Documents",
        ["downloads"] = "Downloads",
        ["pictures"] = "Pictures",
        ["videos"] = "Videos",
        ["music"] = "Music",
    };

    public static bool IsAliasedPath(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Any(char.IsControl))
        {
            return false;
        }

        var separator = input.IndexOfAny(['/', '\\']);
        var first = separator < 0 ? input : input[..separator];
        return Aliases.ContainsKey(first.Trim());
    }

    public static bool TryResolveAliasedPath(string input, out string? path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(input) || input.Any(char.IsControl))
        {
            return false;
        }

        var separator = input.IndexOfAny(['/', '\\']);
        var first = separator < 0 ? input : input[..separator];
        var rest = separator < 0 ? string.Empty : input[(separator + 1)..];
        if (!Aliases.TryGetValue(first.Trim(), out var key) || TryResolveKnownFolder(key, out var basePath) is false || basePath is null)
        {
            return false;
        }

        var combined = rest.Length == 0 ? basePath : Path.GetFullPath(Path.Combine(basePath, rest));
        var relative = Path.GetRelativePath(basePath, combined);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return false;
        }

        path = PathLinkResolver.ResolveExistingLinks(combined);
        return path is not null;
    }

    public static bool TryResolveKnownFolder(string key, out string? path)
    {
        path = null;
        if (!FallbackNames.TryGetValue(key, out var fallbackName))
        {
            return false;
        }

        if (ResolveTestOverride(key) is { } testOverride)
        {
            path = testOverride;
            return true;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            path = ResolveWindowsKnownFolder(key) ?? Path.Combine(home, fallbackName);
        }
        else
        {
            path = ResolveXdgFolder(key, home) ?? Path.Combine(home, fallbackName);
        }

        return !string.IsNullOrWhiteSpace(path) && !path.Any(char.IsControl);
    }

    private static string? ResolveTestOverride(string key)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("ARTAS_ENABLE_TEST_HOOKS"), "1", StringComparison.Ordinal))
        {
            return null;
        }

        var root = Environment.GetEnvironmentVariable("ARTAS_TEST_KNOWN_FOLDER_ROOT");
        if (string.IsNullOrWhiteSpace(root) || root.Any(char.IsControl) || !Path.IsPathFullyQualified(root))
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(root, key));
    }

    public static string? ResolveXdgFolder(string key, string home)
    {
        if (!XdgKeys.TryGetValue(key, out var xdgKey) || string.IsNullOrWhiteSpace(home))
        {
            return null;
        }

        var userDirs = Path.Combine(home, ".config", "user-dirs.dirs");
        try
        {
            if (!File.Exists(userDirs))
            {
                return null;
            }

            foreach (var line in File.ReadLines(userDirs))
            {
                if (!line.StartsWith(xdgKey + "=", StringComparison.Ordinal))
                {
                    continue;
                }

                var value = line[(xdgKey.Length + 1)..].Trim().Trim('"');
                value = value.Replace("${HOME}", home, StringComparison.Ordinal).Replace("$HOME", home, StringComparison.Ordinal);
                if (value.Length == 0 || value.Any(char.IsControl))
                {
                    return null;
                }

                return Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(home, value));
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static string? ResolveWindowsKnownFolder(string key)
    {
        if (!OperatingSystem.IsWindows() || !WindowsRegistryNames.TryGetValue(key, out var registryName))
        {
            return null;
        }

        try
        {
            using var registryKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", writable: false);
            if (registryKey?.GetValue(registryName) is not string value || string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            value = Environment.ExpandEnvironmentVariables(value);
            return value.Any(char.IsControl) || !Path.IsPathFullyQualified(value) ? null : Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }
}
