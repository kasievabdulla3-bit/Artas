using System.Diagnostics;
using Artas.Core.Paths;

namespace Artas.Execution.Search;

internal static class BoundedFileSearcher
{
    private const int MaxEntries = 10_000;
    private static readonly TimeSpan MaxScanTime = TimeSpan.FromMilliseconds(1500);

    public static SearchResult Search(IReadOnlyList<string> roots, string query, bool wantDirectories, int maxResults, CancellationToken cancellationToken, int? maxEntriesOverride = null, TimeSpan? maxScanTimeOverride = null)
    {
        var scan = ScanEntries(roots, maxEntriesOverride ?? MaxEntries, maxScanTimeOverride ?? MaxScanTime, cancellationToken);
        var comparer = TrustedRoot.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var ordered = scan.Entries
            .Where(entry => entry.IsDirectory == wantDirectories && MatchesQuery(Path.GetFileName(entry.Path), query, wantDirectories))
            .Select(entry => entry.Path)
            .Distinct(comparer)
            .OrderBy(path => MatchRank(path, query))
            .ThenBy(path => path, comparer)
            .Take(maxResults)
            .ToArray();
        var considered = scan.Entries.Count(entry => entry.IsDirectory == wantDirectories && MatchesQuery(Path.GetFileName(entry.Path), query, wantDirectories));
        return new SearchResult(ordered, scan.ScannedEntries, scan.SkippedEntries, scan.Truncated || considered > ordered.Length);
    }

    private static bool MatchesQuery(string fileName, string query, bool wantDirectories)
    {
        if (!wantDirectories
            && query.Length > 1
            && query[0] == '.'
            && query.Skip(1).All(static character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'))
        {
            return fileName.EndsWith(query, StringComparison.OrdinalIgnoreCase);
        }

        return fileName.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static int MatchRank(string path, string query)
    {
        var name = Path.GetFileName(path);
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    public static EntryScanResult ScanFiles(IReadOnlyList<string> roots, int maxEntries, TimeSpan maxScanTime, CancellationToken cancellationToken)
    {
        var scan = ScanEntries(roots, maxEntries, maxScanTime, cancellationToken);
        return new EntryScanResult(scan.Entries.Where(entry => !entry.IsDirectory).ToArray(), scan.ScannedEntries, scan.SkippedEntries, scan.Truncated);
    }

    private static EntryScanResult ScanEntries(IReadOnlyList<string> roots, int maxEntries, TimeSpan maxScanTime, CancellationToken cancellationToken)
    {
        var entries = new List<ScannedEntry>(Math.Min(maxEntries, 1024));
        var scanned = 0;
        var skipped = 0;
        var truncated = false;
        var stopwatch = Stopwatch.StartNew();

        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (truncated)
            {
                break;
            }

            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (scanned >= maxEntries || stopwatch.Elapsed >= maxScanTime)
                {
                    truncated = true;
                    break;
                }

                var current = pending.Pop();
                IEnumerator<string>? enumerator = null;
                try
                {
                    enumerator = Directory.EnumerateFileSystemEntries(current).GetEnumerator();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    skipped++;
                    continue;
                }

                using (enumerator)
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (scanned >= maxEntries || stopwatch.Elapsed >= maxScanTime)
                        {
                            truncated = true;
                            break;
                        }

                        string child;
                        try
                        {
                            if (!enumerator.MoveNext())
                            {
                                break;
                            }

                            child = enumerator.Current;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                        {
                            skipped++;
                            break;
                        }

                        scanned++;
                        if (SensitivePathGuard.GetReason(child) is not null)
                        {
                            skipped++;
                            continue;
                        }

                        FileAttributes attributes;
                        long size = 0;
                        try
                        {
                            attributes = File.GetAttributes(child);
                            if ((attributes & FileAttributes.Directory) == 0)
                            {
                                size = new FileInfo(child).Length;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                        {
                            skipped++;
                            continue;
                        }

                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            skipped++;
                            continue;
                        }

                        var isDirectory = (attributes & FileAttributes.Directory) != 0;
                        entries.Add(new ScannedEntry(child, isDirectory, size));
                        if (isDirectory)
                        {
                            pending.Push(child);
                        }
                    }
                }
            }
        }

        return new EntryScanResult(entries, scanned, skipped, truncated);
    }

    internal sealed record ScannedEntry(string Path, bool IsDirectory, long Size);

    internal sealed record EntryScanResult(IReadOnlyList<ScannedEntry> Entries, int ScannedEntries, int SkippedEntries, bool Truncated);

    internal sealed record SearchResult(IReadOnlyList<string> Hits, int ScannedEntries, int SkippedEntries, bool Truncated);
}
