using Artas.Core.Formatting;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Search;

namespace Artas.Execution.Tools;

public sealed class FindLargeFilesToolAction() : SearchToolActionBase(wantDirectories: false)
{
    private const int MaxScanEntries = 10_000;
    private const int MaxLimit = 20;
    private static readonly TimeSpan ScanTime = TimeSpan.FromMilliseconds(1500);

    public override ToolDefinition Definition { get; } = new("find_large_files", "Report largest files and top-level folder sizes from a bounded live local metadata scan.", ToolRiskLevel.ReadOnly, false, false, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var roots = ResolveRoots(request);
        return Validation(roots.Count == 0
            ? ToolValidationResult.Blocked("No existing folder was found for disk analysis.")
            : ToolValidationResult.Allowed(string.Join("; ", roots)));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var roots = ResolveRoots(request);
        if (roots.Count == 0)
        {
            return ToolExecutionResult.Blocked("No existing folder was found for disk analysis.");
        }

        var limit = ReadLimit(request);
        var scan = await Task.Run(() => BoundedFileSearcher.ScanFiles(roots, MaxScanEntries, ScanTime, cancellationToken), cancellationToken).ConfigureAwait(false);
        var files = scan.Entries
            .Where(entry => entry.Size > 0)
            .OrderByDescending(entry => entry.Size)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
        if (files.Length == 0)
        {
            return ToolExecutionResult.Success("No files were found in the bounded scan.");
        }

        var lines = new List<string>
        {
            $"Largest files in the bounded scan ({scan.ScannedEntries} entries checked):",
        };
        foreach (var file in files)
        {
            lines.Add($"• {ExternalTextSanitizer.SanitizeSingleLine(file.Path, 1000)} — {ByteSizeFormatter.Format(file.Size)}");
        }

        var directorySizes = new Dictionary<string, long>(TrustedRoot.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var root in roots)
        {
            foreach (var entry in scan.Entries)
            {
                var relative = Path.GetRelativePath(root, entry.Path);
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                {
                    continue;
                }

                var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Length < 2 || parts[0].Length == 0)
                {
                    continue;
                }

                var topDirectory = Path.Combine(root, parts[0]);
                directorySizes[topDirectory] = directorySizes.TryGetValue(topDirectory, out var current) ? current + entry.Size : entry.Size;
            }
        }

        var topDirectories = directorySizes
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(5)
            .ToArray();
        if (topDirectories.Length != 0)
        {
            lines.Add("Largest top-level folders in the scanned portion:");
            foreach (var pair in topDirectories)
            {
                lines.Add($"• {ExternalTextSanitizer.SanitizeSingleLine(pair.Key, 1000)} — {ByteSizeFormatter.Format(pair.Value)}");
            }
        }

        if (scan.Truncated)
        {
            lines.Add("Analysis was limited by time/entry budget and is not complete disk statistics.");
        }

        if (scan.SkippedEntries != 0)
        {
            lines.Add($"Skipped {scan.SkippedEntries} sensitive, linked or unreadable entries.");
        }

        return ToolExecutionResult.Success(lines[0], string.Join('\n', lines.Skip(1))) with { OutputPaths = files.Select(file => file.Path).ToArray() };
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
        return Math.Clamp(number, 1, MaxLimit);
    }


}
