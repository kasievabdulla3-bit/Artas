using System.Security.Cryptography;
using Artas.Core.Errors;
using Artas.Core.Formatting;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CompareFoldersToolAction : TrustedFileToolAction
{
    private const int MaxEntries = 10000;
    private const long MaxFileHashBytes = 5L * 1024 * 1024;
    private const long MaxTotalHashBytes = 20L * 1024 * 1024;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(3);

    public override ToolDefinition Definition { get; } = new("compare_folders", "Compare two folder trees read-only with bounded stable SHA-256 proof and explicit unverified boundaries.", ToolRiskLevel.ReadOnly, false, false, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolvePair(request, out var left, out var right, out var error))
        {
            return Validation(ToolValidationResult.Blocked(error!));
        }

        return Validation(ToolValidationResult.Allowed($"{left}; {right}"));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolvePair(request, out var left, out var right, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        try
        {
            var comparison = await Task.Run(() => CompareAsync(left!, right!, ReadLimit(request), cancellationToken), cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success(comparison.Verdict, string.Join('\n', comparison.Lines));
        }
        catch (OperationCanceledException)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (ArtasException ex)
        {
            return ToolExecutionResult.Blocked(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ToolExecutionResult.Failed("Folder comparison could not be completed safely.", ex.Message);
        }
    }

    private static async Task<ComparisonResult> CompareAsync(string leftRoot, string rightRoot, int limit, CancellationToken cancellationToken)
    {
        var left = await ScanAsync(leftRoot, cancellationToken).ConfigureAwait(false);
        var right = await ScanAsync(rightRoot, cancellationToken).ConfigureAwait(false);
        if (left.Sensitive || right.Sensitive)
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "Folder comparison is blocked because a tree contains credential-shaped or sensitive paths.");
        }

        var onlyLeft = left.Entries.Keys.Except(right.Entries.Keys, StringComparer.Ordinal).OrderBy(static x => x, StringComparer.Ordinal).ToList();
        var onlyRight = right.Entries.Keys.Except(left.Entries.Keys, StringComparer.Ordinal).OrderBy(static x => x, StringComparer.Ordinal).ToList();
        var typeDiff = new List<string>();
        var sizeDiff = new List<string>();
        var contentDiff = new List<string>();
        var metadataDiff = new List<string>();
        var unverified = new List<string>();
        var hashed = 0;
        long hashBudget = MaxTotalHashBytes;

        foreach (var relative in left.Entries.Keys.Intersect(right.Entries.Keys, StringComparer.Ordinal).OrderBy(static x => x, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var leftEntry = left.Entries[relative];
            var rightEntry = right.Entries[relative];
            if (leftEntry.Kind != rightEntry.Kind)
            {
                typeDiff.Add(relative);
                continue;
            }

            switch (leftEntry.Kind)
            {
                case EntryKind.Directory:
                    continue;
                case EntryKind.Symlink:
                    if (!string.Equals(leftEntry.LinkTarget, rightEntry.LinkTarget, StringComparison.Ordinal))
                    {
                        metadataDiff.Add(relative);
                    }

                    continue;
                case EntryKind.File:
                    break;
                default:
                    unverified.Add(relative);
                    continue;
            }

            if (leftEntry.Size != rightEntry.Size)
            {
                sizeDiff.Add(relative);
                continue;
            }

            if (leftEntry.Size <= MaxFileHashBytes && leftEntry.Size <= hashBudget)
            {
                hashBudget -= leftEntry.Size;
                var leftHash = StableSha256(Path.Combine(leftRoot, relative), leftEntry, cancellationToken);
                var rightHash = StableSha256(Path.Combine(rightRoot, relative), rightEntry, cancellationToken);
                if (leftHash is null || rightHash is null)
                {
                    unverified.Add(relative);
                }
                else
                {
                    hashed++;
                    if (!string.Equals(leftHash, rightHash, StringComparison.Ordinal))
                    {
                        contentDiff.Add(relative);
                    }
                }

                continue;
            }

            if (leftEntry.LastWriteTicks != rightEntry.LastWriteTicks)
            {
                metadataDiff.Add(relative);
            }
            else
            {
                unverified.Add(relative);
            }
        }

        var truncated = left.Truncated || right.Truncated;
        var inaccessible = left.Inaccessible + right.Inaccessible;
        var different = onlyLeft.Count != 0 || onlyRight.Count != 0 || typeDiff.Count != 0 || sizeDiff.Count != 0 || contentDiff.Count != 0 || metadataDiff.Count != 0;
        var incomplete = truncated || inaccessible != 0 || unverified.Count != 0;
        var verdict = incomplete
            ? "Verdict: complete equality cannot be proven within the scan/hash limits."
            : different
                ? "Verdict: folder trees differ."
                : "Verdict: folder trees match by fully verified structure and file content.";
        var lines = new List<string>
        {
            $"Folder comparison: {ExternalTextSanitizer.SanitizeSingleLine(leftRoot, 1000)} ↔ {ExternalTextSanitizer.SanitizeSingleLine(rightRoot, 1000)}",
            $"Only in first: {onlyLeft.Count}; only in second: {onlyRight.Count}",
            $"Differences: type {typeDiff.Count}, size {sizeDiff.Count}, content {contentDiff.Count}, metadata/links {metadataDiff.Count}",
        };
        if (hashed != 0)
        {
            lines.Add($"Exactly verified with stable SHA-256: {hashed} files");
        }

        if (unverified.Count != 0)
        {
            lines.Add($"Not hash-verified because of size/hash budgets, type, instability or disappearance: {unverified.Count} objects; equality is not proven for them");
        }

        if (inaccessible != 0)
        {
            lines.Add($"Unreadable or vanished objects: {inaccessible}; comparison is incomplete");
        }

        if (truncated)
        {
            lines.Add($"Scan was limited to {MaxEntries} entries/{ScanBudget.TotalSeconds:0.0}s; comparison is incomplete");
        }

        var examples = new List<string>();
        AddExamples(examples, "only in first", onlyLeft, limit);
        AddExamples(examples, "only in second", onlyRight, limit);
        AddExamples(examples, "different content", contentDiff, limit);
        AddExamples(examples, "different size", sizeDiff, limit);
        AddExamples(examples, "different type", typeDiff, limit);
        AddExamples(examples, "different metadata/link", metadataDiff, limit);
        if (examples.Count != 0)
        {
            lines.Add("Examples:");
            lines.AddRange(examples);
        }

        lines.Add(verdict);
        return new ComparisonResult(verdict, lines);
    }

    private static async Task<MetadataScan> ScanAsync(string root, CancellationToken cancellationToken)
    {
        var entries = new Dictionary<string, CompareEntry>(StringComparer.Ordinal);
        var candidates = new List<(string Relative, string FullPath, long Size, long LastWriteTicks)>();
        var inaccessible = 0;
        var sensitive = false;
        var truncated = false;
        var deadline = DateTime.UtcNow + ScanBudget;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0 && !truncated && !sensitive)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline || entries.Count >= MaxEntries)
            {
                truncated = true;
                break;
            }

            var current = pending.Pop();
            string[] children;
            try
            {
                children = Directory.EnumerateFileSystemEntries(current).Take(MaxEntries + 1).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                inaccessible++;
                continue;
            }

            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > deadline || entries.Count >= MaxEntries)
                {
                    truncated = true;
                    break;
                }

                try
                {
                    if (SensitivePathGuard.GetReason(child) is not null)
                    {
                        sensitive = true;
                        break;
                    }

                    var attributes = File.GetAttributes(child);
                    var isDirectory = (attributes & FileAttributes.Directory) != 0;
                    var isReparse = (attributes & FileAttributes.ReparsePoint) != 0;
                    var relative = Path.GetRelativePath(root, child).Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
                    if (isReparse)
                    {
                        FileSystemInfo info = isDirectory ? new DirectoryInfo(child) : new FileInfo(child);
                        if (isDirectory)
                        {
                            entries[relative] = new CompareEntry(EntryKind.ReparseDirectory, 0, null, 0);
                            continue;
                        }

                        if (info.LinkTarget is null)
                        {
                            entries[relative] = new CompareEntry(EntryKind.ReparseDirectory, 0, null, 0);
                            continue;
                        }

                        if (ResolvedLinkTargetIsSensitive(info, child))
                        {
                            sensitive = true;
                            break;
                        }

                        entries[relative] = new CompareEntry(EntryKind.Symlink, 0, info.LinkTarget, 0);
                        continue;
                    }

                    if (isDirectory)
                    {
                        entries[relative] = new CompareEntry(EntryKind.Directory, 0, null, 0);
                        pending.Push(child);
                        continue;
                    }

                    var file = new FileInfo(child);
                    if ((attributes & FileAttributes.Device) != 0)
                    {
                        entries[relative] = new CompareEntry(EntryKind.Other, 0, null, 0);
                        continue;
                    }

                    entries[relative] = new CompareEntry(EntryKind.File, file.Length, null, file.LastWriteTimeUtc.Ticks);
                    candidates.Add((relative, child, file.Length, file.LastWriteTimeUtc.Ticks));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    inaccessible++;
                }
            }
        }

        if (pending.Count != 0)
        {
            truncated = true;
        }

        return new MetadataScan(entries, truncated, inaccessible, sensitive);
    }

    private static string? StableSha256(string path, CompareEntry expected, CancellationToken cancellationToken)
    {
        try
        {
            var before = new FileInfo(path);
            if (!before.Exists || before.Length != expected.Size || before.LastWriteTimeUtc.Ticks != expected.LastWriteTicks)
            {
                return null;
            }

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
                if (total > expected.Size || total > MaxFileHashBytes)
                {
                    return null;
                }

                incremental.AppendData(buffer, 0, read);
            }

            if (total != expected.Size)
            {
                return null;
            }

            var after = new FileInfo(path);
            return after.Length == expected.Size && after.LastWriteTimeUtc.Ticks == expected.LastWriteTicks
                ? Convert.ToHexString(incremental.GetHashAndReset())
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool ResolvedLinkTargetIsSensitive(FileSystemInfo info, string linkPath)
    {
        try
        {
            var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            if (target is null && info.LinkTarget is not null)
            {
                target = Path.GetFullPath(Path.IsPathRooted(info.LinkTarget) ? info.LinkTarget : Path.Combine(Path.GetDirectoryName(linkPath)!, info.LinkTarget));
            }

            return target is not null && SensitivePathGuard.GetReason(target) is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    private static void AddExamples(List<string> output, string label, IReadOnlyList<string> paths, int limit)
    {
        foreach (var path in paths)
        {
            if (output.Count >= limit)
            {
                return;
            }

            output.Add($"• {label}: {ExternalTextSanitizer.SanitizeSingleLine(path, 500)}");
        }
    }

    private static int ReadLimit(ToolExecutionRequest request)
    {
        if (!request.Intent.Arguments.TryGetValue("limit", out var raw))
        {
            return 8;
        }

        try
        {
            return Math.Clamp(Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture), 1, 20);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            return 8;
        }
    }

    private static bool TryResolvePair(ToolExecutionRequest request, out string? left, out string? right, out string? error)
    {
        left = null;
        right = null;
        error = null;
        if (!TryReadPath(request, "left", out var leftInput) || !TryReadPath(request, "right", out var rightInput))
        {
            error = "compare_folders requires explicit left and right folder paths.";
            return false;
        }

        if (!TryResolveFolder(leftInput, request.TrustedRoot, out left, out error) || !TryResolveFolder(rightInput, request.TrustedRoot, out right, out error))
        {
            return false;
        }

        if (TrustedRoot.PathsEqual(left!, right!))
        {
            error = "Both arguments resolve to the same folder; comparison is unnecessary.";
            return false;
        }

        return true;
    }

    private static bool TryReadPath(ToolExecutionRequest request, string key, out string value)
    {
        value = request.Intent.Arguments.TryGetValue(key, out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
        return !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
    }

    private static bool TryResolveFolder(string input, TrustedRoot? root, out string? resolved, out string? error)
    {
        resolved = null;
        error = null;
        try
        {
            string candidate;
            if (KnownUserFolders.TryResolveAliasedPath(input, out var knownPath) && knownPath is not null)
            {
                candidate = knownPath;
            }
            else if (Path.IsPathRooted(input))
            {
                candidate = Path.GetFullPath(input);
                candidate = PathLinkResolver.ResolveExistingLinks(candidate) ?? candidate;
            }
            else
            {
                if (root is null)
                {
                    error = "Relative comparison paths require a trusted project folder.";
                    return false;
                }

                candidate = SafePathResolver.ResolveWithin(root, input, mustExist: true);
            }

            SensitivePathGuard.EnsureNotSensitive(candidate);
            if (!Directory.Exists(candidate))
            {
                error = $"Not found or not a folder: {input}";
                return false;
            }


            resolved = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArtasException)
        {
            error = ex.Message;
            return false;
        }
    }

    private enum EntryKind { File, Directory, Symlink, ReparseDirectory, Other }
    private sealed record CompareEntry(EntryKind Kind, long Size, string? LinkTarget, long LastWriteTicks);
    private sealed record MetadataScan(Dictionary<string, CompareEntry> Entries, bool Truncated, int Inaccessible, bool Sensitive);
    private sealed record ComparisonResult(string Verdict, List<string> Lines);
}
