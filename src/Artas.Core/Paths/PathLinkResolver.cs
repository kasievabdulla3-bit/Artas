namespace Artas.Core.Paths;

public static class PathLinkResolver
{
    public static string? ResolveExistingLinks(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            return null;
        }

        var current = root;
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".")
        {
            return Path.GetFullPath(current);
        }

        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0)
            {
                continue;
            }

            current = Path.Combine(current, segment);
            for (var hop = 0; hop < 16; hop++)
            {
                FileSystemInfo? info = Directory.Exists(current)
                    ? new DirectoryInfo(current)
                    : File.Exists(current)
                        ? new FileInfo(current)
                        : null;
                if (info?.LinkTarget is null)
                {
                    break;
                }

                var target = info.ResolveLinkTarget(returnFinalTarget: false);
                if (target is null)
                {
                    return null;
                }

                current = target.FullName;
                if (hop == 15)
                {
                    return null;
                }
            }
        }

        return Path.GetFullPath(current);
    }
}
