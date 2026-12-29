using System.Diagnostics;
using System.Text;
using Artas.Core.Paths;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Search;

namespace Artas.Execution.Tools;

public sealed class SearchTextInFilesToolAction() : SearchToolActionBase(wantDirectories: false)
{
    private const int MaxScanEntries = 6000;
    private const int MaxResults = 20;
    private const int MaxPerFile = 3;
    private const int MaxLinesPerFile = 20_000;
    private const long MaxTotalBytes = 24L * 1024 * 1024;
    private static readonly TimeSpan MetadataScanTime = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan TotalReadTime = TimeSpan.FromMilliseconds(2200);

    public override ToolDefinition Definition { get; } = new("search_text_in_files", "Search bounded plaintext, RTF and Open XML document content locally with redacted snippets.", ToolRiskLevel.ReadOnly, false, false, false);

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetQuery(request, out var query, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        var roots = ResolveRoots(request);
        if (roots.Count == 0)
        {
            return ToolExecutionResult.Blocked("No existing searchable folder was found.");
        }

        var limit = ReadLimit(request);
        var stopwatch = Stopwatch.StartNew();
        var result = await Task.Run(() => SearchContent(roots, query!, limit, stopwatch, cancellationToken), cancellationToken).ConfigureAwait(false);
        var lines = new List<string>
        {
            result.MatchedFileCount == 0
                ? "Text was not found in searchable local files within the bounded scan."
                : $"Text found in {result.MatchedFileCount} file(s); showing {result.Files.Count} after a bounded scan.",
        };

        foreach (var file in result.Files)
        {
            lines.Add(ExternalTextSanitizer.SanitizeSingleLine(file.Path, 1000));
            foreach (var match in file.Matches)
            {
                lines.Add($"  line {match.LineNumber}: {match.Snippet}");
            }
        }

        if (result.Incomplete)
        {
            lines.Add("Search was limited by time/entry/byte/document budget and may be incomplete.");
        }

        if (result.SkippedLarge != 0 || result.SkippedBinary != 0 || result.SkippedUnreadable != 0 || result.ScanSkippedEntries != 0)
        {
            lines.Add($"Skipped: {result.SkippedLarge} large, {result.SkippedBinary} binary/unsupported, {result.SkippedUnreadable} unreadable, {result.ScanSkippedEntries} sensitive/linked/unreadable scan entries.");
        }

        return ToolExecutionResult.Success(lines[0], string.Join('\n', lines.Skip(1))) with { OutputPaths = result.Files.Select(file => file.Path).ToArray(), OutputIsComplete = !result.Incomplete && result.MatchedFileCount == result.Files.Count };
    }

    private static ContentSearchResult SearchContent(IReadOnlyList<string> roots, string query, int limit, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var scan = BoundedFileSearcher.ScanFiles(roots, MaxScanEntries, MetadataScanTime, cancellationToken);
        var files = scan.Entries.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
        var matches = new List<FileMatches>();
        var matchedFileCount = 0;
        long readBytes = 0;
        var readFiles = 0;
        var skippedLarge = 0;
        var skippedBinary = 0;
        var skippedUnreadable = 0;
        var incomplete = scan.Truncated;

        foreach (var entry in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stopwatch.Elapsed >= TotalReadTime || readBytes >= MaxTotalBytes)
            {
                incomplete = true;
                break;
            }

            if (entry.Size <= 0)
            {
                continue;
            }

            var effectiveSize = IsOfficeLike(entry.Path) ? Math.Min(entry.Size, SearchableTextExtractor.OfficeMaxFileBytes) : Math.Min(entry.Size, SearchableTextExtractor.PlainTextMaxFileBytes);
            if (readBytes + effectiveSize > MaxTotalBytes)
            {
                incomplete = true;
                break;
            }

            var extraction = SearchableTextExtractor.Extract(entry.Path, entry.Size, cancellationToken);
            if (extraction.SkipReason == SearchableTextExtractor.ExtractionSkipReason.Large)
            {
                skippedLarge++;
                continue;
            }

            if (extraction.SkipReason == SearchableTextExtractor.ExtractionSkipReason.Binary)
            {
                skippedBinary++;
                continue;
            }

            if (extraction.SkipReason == SearchableTextExtractor.ExtractionSkipReason.Unreadable || extraction.Text is null)
            {
                skippedUnreadable++;
                continue;
            }

            readBytes += effectiveSize;
            readFiles++;
            incomplete |= extraction.Truncated;
            var fileMatches = new List<LineMatch>(MaxPerFile);
            var lineNumber = 0;
            foreach (var line in EnumerateLines(extraction.Text))
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (lineNumber > MaxLinesPerFile)
                {
                    incomplete = true;
                    break;
                }

                if (!line.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var compact = CompactWhitespace(line.Trim());
                if (compact.Length > 160)
                {
                    compact = compact[..160];
                }

                var (redacted, _) = PrivacyGateway.Redact(compact);
                fileMatches.Add(new LineMatch(lineNumber, ExternalTextSanitizer.SanitizeSingleLine(redacted, 140)));
                if (fileMatches.Count >= MaxPerFile)
                {
                    break;
                }
            }

            if (fileMatches.Count != 0)
            {
                matchedFileCount++;
                if (matches.Count < limit)
                {
                    matches.Add(new FileMatches(entry.Path, fileMatches));
                }
            }
        }

        return new ContentSearchResult(matches, matchedFileCount, readFiles, scan.ScannedEntries, scan.SkippedEntries, skippedUnreadable, skippedLarge, skippedBinary, incomplete);

        static IEnumerable<string> EnumerateLines(string text)
        {
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line)
            {
                yield return line;
            }
        }
    }

    private static bool IsOfficeLike(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    }

    private static string CompactWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length != 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static int ReadLimit(ToolExecutionRequest request)
    {
        if (!request.Intent.Arguments.TryGetValue("limit", out var value))
        {
            return 10;
        }

        var number = value switch
        {
            int integer => integer,
            long integer when integer is >= int.MinValue and <= int.MaxValue => (int)integer,
            _ => 10,
        };
        return Math.Clamp(number, 1, MaxResults);
    }

    private sealed record LineMatch(int LineNumber, string Snippet);

    private sealed record FileMatches(string Path, IReadOnlyList<LineMatch> Matches);

    private sealed record ContentSearchResult(
        IReadOnlyList<FileMatches> Files,
        int MatchedFileCount,
        int ReadFiles,
        int ScannedEntries,
        int ScanSkippedEntries,
        int SkippedUnreadable,
        int SkippedLarge,
        int SkippedBinary,
        bool Incomplete);
}
