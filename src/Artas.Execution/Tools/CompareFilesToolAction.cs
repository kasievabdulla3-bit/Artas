using System.Security.Cryptography;
using Artas.Core.Errors;
using Artas.Core.Formatting;
using Artas.Core.Paths;
using Artas.Core.Privacy;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Search;

namespace Artas.Execution.Tools;

public sealed class CompareFilesToolAction : IToolAction
{
    private const long MaxHashBytes = 20L * 1024 * 1024;
    private const int MaxDiffLinesPerSide = 800;
    private const int MaxDisplayedDiffLines = 16;

    public ToolDefinition Definition { get; } = new("compare_files", "Compare two files exactly with stable bounded SHA-256 proof and optional text diff evidence.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var validation = TryResolvePair(request, out var left, out var right, out var error);
        return Task.FromResult(validation
            ? ToolValidationResult.Allowed($"{left}; {right}")
            : ToolValidationResult.Blocked(error!));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolvePair(request, out var left, out var right, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        try
        {
            var comparison = await Task.Run(() => Compare(left!, right!, cancellationToken), cancellationToken).ConfigureAwait(false);
            var lines = new List<string>
            {
                $"File comparison: {ExternalTextSanitizer.SanitizeSingleLine(left!, 1000)} ↔ {ExternalTextSanitizer.SanitizeSingleLine(right!, 1000)}",
                $"Sizes: {ByteSizeFormatter.Format(comparison.LeftSize)} and {ByteSizeFormatter.Format(comparison.RightSize)}",
                comparison.Verdict,
            };
            lines.AddRange(comparison.DiffLines);
            return ToolExecutionResult.Success(comparison.Verdict, string.Join('\n', lines));
        }
        catch (OperationCanceledException)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolExecutionResult.Failed("Could not read one of the files.", ex.Message);
        }
    }

    private static Comparison Compare(string left, string right, CancellationToken cancellationToken)
    {
        var leftInfo = new FileInfo(left);
        var rightInfo = new FileInfo(right);
        string verdict;
        var exactEqual = false;
        if (leftInfo.Length != rightInfo.Length)
        {
            verdict = "Verdict: files differ by size, so their content cannot be identical.";
        }
        else if (leftInfo.Length > MaxHashBytes)
        {
            verdict = $"Verdict: files are larger than the bounded hash limit of {ByteSizeFormatter.Format(MaxHashBytes)}; exact equality was not proven.";
        }
        else
        {
            var leftHash = StableSha256(left, cancellationToken);
            var rightHash = StableSha256(right, cancellationToken);
            if (leftHash.Outcome != HashOutcome.Complete || rightHash.Outcome != HashOutcome.Complete)
            {
                verdict = "Verdict: a file changed, was too large during reading, or became unavailable; exact equality was not proven.";
            }
            else if (leftHash.Hash == rightHash.Hash)
            {
                exactEqual = true;
                verdict = "Verdict: files are exactly identical by stable full SHA-256.";
            }
            else
            {
                verdict = "Verdict: files differ by content (stable full SHA-256).";
            }
        }

        var diffLines = exactEqual ? [] : BuildTextDiff(left, right, leftInfo.Length, rightInfo.Length, cancellationToken);
        return new Comparison(leftInfo.Length, rightInfo.Length, verdict, diffLines);
    }

    private static StableHash StableSha256(string path, CancellationToken cancellationToken)
    {
        FileInfo before;
        try
        {
            before = new FileInfo(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StableHash.Incomplete();
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
            using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1024 * 1024];
            long total = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxHashBytes)
                {
                    return StableHash.Incomplete();
                }

                incremental.AppendData(buffer, 0, read);
            }

            var after = new FileInfo(path);
            if (after.Length != before.Length || after.LastWriteTimeUtc != before.LastWriteTimeUtc)
            {
                return StableHash.Incomplete();
            }

            return StableHash.Complete(Convert.ToHexString(incremental.GetHashAndReset()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return StableHash.Incomplete();
        }
    }

    private static List<string> BuildTextDiff(string left, string right, long leftSize, long rightSize, CancellationToken cancellationToken)
    {
        var leftExtraction = SearchableTextExtractor.Extract(left, leftSize, cancellationToken);
        var rightExtraction = SearchableTextExtractor.Extract(right, rightSize, cancellationToken);
        if (leftExtraction.Text is null || rightExtraction.Text is null)
        {
            return ["No bounded semantic text preview is available for this file type, size, or encoding."];
        }

        var leftLines = NormalizedLines(leftExtraction.Text);
        var rightLines = NormalizedLines(rightExtraction.Text);
        var leftTruncated = leftExtraction.Truncated || leftLines.Length > MaxDiffLinesPerSide;
        var rightTruncated = rightExtraction.Truncated || rightLines.Length > MaxDiffLinesPerSide;
        var operations = DiffOperations(leftLines.Take(MaxDiffLinesPerSide).ToArray(), rightLines.Take(MaxDiffLinesPerSide).ToArray(), cancellationToken);
        if (operations.Count == 0)
        {
            return ["Extracted text lines match after line-ending normalization; any exact-byte difference is in encoding, whitespace representation, or file metadata."];
        }

        var lines = new List<string>
        {
            leftTruncated || rightTruncated
                ? "Bounded semantic text diff (truncated; exact verdict is byte-level):"
                : "Semantic text diff (exact verdict is byte-level):",
        };
        foreach (var operation in operations.Take(MaxDisplayedDiffLines))
        {
            var text = PrivacyGateway.Redact(operation.Text).Text;
            lines.Add($"{operation.Marker} line {operation.LineNumber}: {ExternalTextSanitizer.SanitizeSingleLine(text, 140)}");
        }

        if (operations.Count > MaxDisplayedDiffLines)
        {
            lines.Add($"…and {operations.Count - MaxDisplayedDiffLines} more differing inserted/deleted lines.");
        }

        return lines;
    }

    private static string[] NormalizedLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private static List<DiffOperation> DiffOperations(string[] left, string[] right, CancellationToken cancellationToken)
    {
        var lengths = new int[left.Length + 1, right.Length + 1];
        for (var i = left.Length - 1; i >= 0; i--)
        {
            for (var j = right.Length - 1; j >= 0; j--)
            {
                lengths[i, j] = left[i] == right[j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        var operations = new List<DiffOperation>();
        var x = 0;
        var y = 0;
        while (x < left.Length || y < right.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (x < left.Length && y < right.Length && left[x] == right[y])
            {
                x++;
                y++;
                continue;
            }

            if (y < right.Length && (x == left.Length || lengths[x, y + 1] >= lengths[x + 1, y]))
            {
                operations.Add(new DiffOperation("+", y + 1, right[y]));
                y++;
            }
            else if (x < left.Length)
            {
                operations.Add(new DiffOperation("-", x + 1, left[x]));
                x++;
            }
        }

        return operations;
    }

    private static bool TryResolvePair(ToolExecutionRequest request, out string? left, out string? right, out string? error)
    {
        left = null;
        right = null;
        error = null;
        if (!TryReadPath(request, "left", out var leftInput) || !TryReadPath(request, "right", out var rightInput))
        {
            error = "compare_files requires explicit left and right file paths.";
            return false;
        }

        if (!TryResolveFile(leftInput, request.TrustedRoot, out left, out error) || !TryResolveFile(rightInput, request.TrustedRoot, out right, out error))
        {
            return false;
        }

        if (string.Equals(left, right, TrustedRoot.PathComparison))
        {
            error = "Both arguments resolve to the same file; comparison is unnecessary.";
            return false;
        }

        return true;
    }

    private static bool TryReadPath(ToolExecutionRequest request, string key, out string value)
    {
        value = request.Intent.Arguments.TryGetValue(key, out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        return !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
    }

    private static bool TryResolveFile(string input, TrustedRoot? root, out string? resolved, out string? error)
    {
        resolved = null;
        error = null;
        try
        {
            var candidate = Path.IsPathRooted(input)
                ? Path.GetFullPath(input)
                : root is null
                    ? throw new InvalidOperationException("Relative comparison paths require a trusted project folder.")
                    : SafePathResolver.ResolveWithin(root, input, mustExist: true);
            if (Path.IsPathRooted(input))
            {
                candidate = PathLinkResolver.ResolveExistingLinks(candidate) ?? candidate;
            }

            SensitivePathGuard.EnsureNotSensitive(candidate);
            if (!File.Exists(candidate))
            {
                error = $"Not found or not a file: {input}";
                return false;
            }

            var attributes = File.GetAttributes(candidate);
            if ((attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
            {
                error = $"Not an ordinary file: {input}";
                return false;
            }


            resolved = candidate;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArtasException)
        {
            error = ex.Message;
            return false;
        }
    }

    private sealed record Comparison(long LeftSize, long RightSize, string Verdict, List<string> DiffLines);
    private sealed record DiffOperation(string Marker, int LineNumber, string Text);
    private sealed record StableHash(HashOutcome Outcome, string? Hash)
    {
        public static StableHash Complete(string hash) => new(HashOutcome.Complete, hash);
        public static StableHash Incomplete() => new(HashOutcome.Incomplete, null);
    }
    private enum HashOutcome { Complete, Incomplete }
}
