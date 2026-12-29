using System.Security.Cryptography;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;

namespace Artas.Execution.Tools;

internal sealed record ArchiveEntryPlan(string SourcePath, string ArchiveName, long Size, long LastWriteTicks, bool IsDirectory, bool ExecutableContent);

internal sealed record ArchiveSourcePlan(IReadOnlyList<ArchiveEntryPlan> Entries, long TotalBytes, bool ContainsExecutable, string Fingerprint)
{
    public int FileCount => Entries.Count(static entry => !entry.IsDirectory);
}

internal static class ArchiveSourceScanner
{
    private const int MaxEntries = 5000;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(6);
    public static async Task<ArchiveSourcePlan> ScanAsync(string source, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        List<ArchiveEntryPlan> entries = [];
        List<string> regularFiles = [];
        var containsExecutable = false;
        long totalBytes = 0;

        if (File.GetAttributes(source).HasFlag(FileAttributes.Directory))
        {
            var rootName = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            EnsureSafeArchiveName(rootName + '/', source);
            entries.Add(new ArchiveEntryPlan(source, rootName + '/', 0, 0, true, false));
            var pending = new Stack<string>();
            pending.Push(source);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DateTime.UtcNow - started > ScanBudget)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source scan exceeded the safety time budget.", source);
                }

                var current = pending.Pop();
                var children = Directory.EnumerateFileSystemEntries(current).Take(MaxEntries + 1).OrderBy(static path => path, StringComparer.Ordinal).ToArray();
                foreach (var child in children)
                {
                    if (entries.Count >= MaxEntries)
                    {
                        throw new ArtasException(ArtasErrorCode.InvalidInput, $"Archive source has more than {MaxEntries} entries; complete safe archiving cannot be proven.", source);
                    }

                    SensitivePathGuard.EnsureNotSensitive(child);
                    var attributes = File.GetAttributes(child);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Archive source contains a symlink, junction or reparse point; archiving is blocked.", child);
                    }

                    var relative = Path.GetRelativePath(source, child).Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
                    var archiveName = rootName + '/' + relative;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        EnsureSafeArchiveName(archiveName, child);
                        entries.Add(new ArchiveEntryPlan(child, archiveName.TrimEnd('/') + '/', 0, 0, true, false));
                        pending.Push(child);
                    }
                    else
                    {
                        var info = new FileInfo(child);
                        totalBytes += info.Length;
                        if (totalBytes > MaxBytes)
                        {
                            throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source is too large for bounded autonomous archiving.", source);
                        }

                        EnsureSafeArchiveName(archiveName, child);
                        entries.Add(new ArchiveEntryPlan(child, archiveName, info.Length, info.LastWriteTimeUtc.Ticks, false, false));
                        regularFiles.Add(child);
                    }
                }
            }
        }
        else
        {
            SensitivePathGuard.EnsureNotSensitive(source);
            var attributes = File.GetAttributes(source);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArtasException(ArtasErrorCode.PathUsesUnsafeLink, "Archive source is a symlink, junction or reparse point; archiving is blocked.", source);
            }

            var info = new FileInfo(source);
            totalBytes = info.Length;
            if (totalBytes > MaxBytes)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source is too large for bounded autonomous archiving.", source);
            }

            var archiveName = Path.GetFileName(source);
            EnsureSafeArchiveName(archiveName, source);
            entries.Add(new ArchiveEntryPlan(source, archiveName, info.Length, info.LastWriteTimeUtc.Ticks, false, false));
            regularFiles.Add(source);
        }

        var deadline = started + ScanBudget;
        var executableByPath = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in regularFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source content inspection exceeded the safety time budget.");
            }
            var executable = ExecutableContentPolicy.HasExecutableSuffix(file) || HasExecutableMagic(file);
            if (executable)
            {
                containsExecutable = true;
                executableByPath.Add(file);
            }
        }

        entries = entries.Select(entry => entry with { ExecutableContent = executableByPath.Contains(entry.SourcePath) }).ToList();
        EnsureNoPortableNameConflicts(entries, source);
        var canonical = string.Join('\n', entries.Select(entry => string.Join('\x1f', entry.ArchiveName, entry.IsDirectory ? "d" : "f", entry.Size.ToString(System.Globalization.CultureInfo.InvariantCulture), entry.LastWriteTicks.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        var fingerprint = "archive-source:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\n" + canonical)));
        return new ArchiveSourcePlan(entries, totalBytes, containsExecutable, fingerprint);
    }

    private static void EnsureNoPortableNameConflicts(List<ArchiveEntryPlan> entries, string source)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var key = entry.ArchiveName.TrimEnd('/');
            if (!seen.Add(key))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source contains names that differ only by case and would conflict when extracted on Windows or macOS.", source);
            }

            if (!entry.IsDirectory)
            {
                fileKeys.Add(key);
            }
        }

        foreach (var fileKey in fileKeys)
        {
            var parts = fileKey.Split('/');
            for (var length = 1; length < parts.Length; length++)
            {
                if (fileKeys.Contains(string.Join('/', parts.Take(length))))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source contains a file/folder path conflict when interpreted case-insensitively.", source);
                }
            }
        }
    }

    private static void EnsureSafeArchiveName(string archiveName, string sourcePath)
    {
        var raw = archiveName.TrimEnd('/');
        var parts = raw.Split('/');
        var invalid = raw.Length == 0
            || raw[0] == '/'
            || raw.Length > 900
            || archiveName.Contains('\\', StringComparison.Ordinal)
            || raw.Any(static c => c < 32)
            || parts.Any(static part => part.Length == 0 || part is "." or ".." || part.Length > 200 || part.EndsWith(' ') || part.EndsWith('.') || part.Any(static c => c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|') || IsWindowsDeviceName(part));
        if (invalid)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Archive source contains a filename that would be unsafe or ambiguous when extracted on another platform.", sourcePath);
        }
    }

    private static bool IsWindowsDeviceName(string part)
    {
        var stem = part.Split('.', 2)[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3]) && stem[3] is >= '1' and <= '9');
    }

    private static bool HasExecutableMagic(string path) => ExecutableContentPolicy.HasExecutableMagic(path);
}
