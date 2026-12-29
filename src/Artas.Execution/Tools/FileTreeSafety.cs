using System.Security.Cryptography;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;

namespace Artas.Execution.Tools;

internal static class FileTreeSafety
{
    public static string Fingerprint(string rootPath, int maxEntries, CancellationToken cancellationToken) =>
        Fingerprint(rootPath, maxEntries, includeRootPath: true, prefix: "tree:", cancellationToken);

    internal static string RelativeFingerprint(string rootPath, int maxEntries, CancellationToken cancellationToken) =>
        Fingerprint(rootPath, maxEntries, includeRootPath: false, prefix: "relative-tree:", cancellationToken);

    private static string Fingerprint(string rootPath, int maxEntries, bool includeRootPath, string prefix, CancellationToken cancellationToken)
    {
        if (File.Exists(rootPath))
        {
            var file = new FileInfo(rootPath);
            return $"file:{rootPath}:{file.Length}:{file.LastWriteTimeUtc.Ticks}";
        }

        var records = new List<string>();
        var pending = new Stack<string>();
        pending.Push(rootPath);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                if (records.Count >= maxEntries)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Folder is too large for complete recursive validation.", rootPath);
                }

                SensitivePathGuard.EnsureNotSensitive(child);
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Folder contains a symlink, junction or reparse point; recursive operation is blocked.", child);
                }

                var relative = Path.GetRelativePath(rootPath, child);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    records.Add($"d:{relative}");
                    pending.Push(child);
                }
                else
                {
                    var file = new FileInfo(child);
                    records.Add($"f:{relative}:{file.Length}:{file.LastWriteTimeUtc.Ticks}");
                }
            }
        }

        records.Sort(StringComparer.Ordinal);
        var canonical = (includeRootPath ? rootPath + "\n" : string.Empty) + string.Join('\n', records);
        return prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static (int Entries, long Bytes) Measure(string rootPath, int maxEntries, CancellationToken cancellationToken)
    {
        if (File.Exists(rootPath))
        {
            return (1, new FileInfo(rootPath).Length);
        }

        var entries = 0;
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(rootPath);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                entries++;
                if (entries > maxEntries)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Folder is too large for complete recursive validation.", rootPath);
                }

                SensitivePathGuard.EnsureNotSensitive(child);
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Folder contains a symlink, junction or reparse point; recursive operation is blocked.", child);
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(child);
                }
                else
                {
                    bytes += new FileInfo(child).Length;
                }
            }
        }

        return (entries, bytes);
    }

    public static void EnsureNoReparsePoints(string rootPath, int maxEntries, CancellationToken cancellationToken)
    {
        var entries = 0;
        var pending = new Stack<string>();
        pending.Push(rootPath);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var child in Directory.EnumerateFileSystemEntries(current))
            {
                entries++;
                if (entries > maxEntries)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Folder is too large for complete reparse-point safety validation.", rootPath);
                }

                SensitivePathGuard.EnsureNotSensitive(child);
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Folder contains a symlink, junction or reparse point; recursive operation is blocked.", child);
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(child);
                }
            }
        }
    }
}
