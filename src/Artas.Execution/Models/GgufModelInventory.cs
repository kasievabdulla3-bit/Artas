using System.Text.RegularExpressions;
using Artas.Core.Models;

namespace Artas.Execution.Models;

public static partial class GgufModelInventory
{
    private const int MaxFiles = 128;
    private const int MaxEntriesPerDirectory = 4096;

    public static async Task<IReadOnlyList<LocalModelInfo>> DiscoverAsync(IEnumerable<string> directories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(directories);
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var candidates = new SortedDictionary<string, string>(comparison);
        foreach (var directory in directories.Where(static path => !string.IsNullOrWhiteSpace(path)).Select(static path => path.Trim()).Distinct(comparison))
        {
            string fullDirectory;
            try
            {
                fullDirectory = Path.GetFullPath(directory);
                if (!Directory.Exists(fullDirectory))
                {
                    continue;
                }

                var entries = 0;
                foreach (var file in Directory.EnumerateFiles(fullDirectory, "*", new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true }).Where(static file => file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    entries++;
                    if (entries > MaxEntriesPerDirectory || candidates.Count >= MaxFiles)
                    {
                        break;
                    }

                    try
                    {
                        var fullPath = Path.GetFullPath(file);
                        if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) == 0
                            && (!MultipartGgufPlan.HasShardSuffix(fullPath) || MultipartGgufPlan.TryCreate(fullPath, out _)))
                        {
                            candidates[fullPath] = fullPath;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        }

        var paths = candidates.Values.Take(MaxFiles).ToList();
        var models = new List<LocalModelInfo>(paths.Count);
        var parseDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > parseDeadline)
            {
                break;
            }
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0)
                {
                    continue;
                }

                var gguf = GgufMetadataReader.Read(path);
                var name = Path.GetFileName(path);
                var filenameParams = ParseFilenameParams(name);
                var filenameQuant = ParseFilenameQuant(name);
                var multipart = MultipartGgufPlan.TryCreate(path, out var multipartPlan) && multipartPlan is not null;
                var multipartBytes = info.Length;
                var missingParts = 0;
                if (multipart)
                {
                    (multipartBytes, missingParts) = MultipartWeightEvidence(multipartPlan!);
                }

                var sizeBytes = multipart ? multipartBytes : info.Length;
                var catalogArtifact = PinnedModelCatalog.All.FirstOrDefault(candidate => string.Equals(candidate.FileName, name, StringComparison.OrdinalIgnoreCase));
                if (catalogArtifact is not null)
                {
                    sizeBytes = catalogArtifact.SizeBytes;
                }

                var metadataMoe = gguf?.ExpertCount is > 0
                    && gguf.ExpertUsedCount is > 0
                    && gguf.ExpertUsedCount <= gguf.ExpertCount;
                models.Add(new LocalModelInfo(
                    path,
                    name,
                    Math.Max(1, sizeBytes / 1024 / 1024),
                    catalogArtifact?.ParamsB ?? gguf?.ParamsB ?? filenameParams,
                    gguf?.Quant ?? filenameQuant,
                    gguf?.Architecture,
                    gguf?.ModelName,
                    gguf?.ParameterCount,
                    gguf?.ContextLength,
                    gguf?.BlockCount,
                    gguf?.FileType,
                    multipart,
                    multipart && missingParts != 0,
                    missingParts,
                    catalogArtifact?.IsMoe ?? metadataMoe,
                    catalogArtifact?.ActiveParamsB ?? 0,
                    catalogArtifact?.MoeGpuWeightRatio ?? 0,
                    catalogArtifact?.Id ?? string.Empty,
                    gguf?.ExpertCount,
                    gguf?.ExpertUsedCount));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        }

        return models;
    }


    private static (long Bytes, int MissingParts) MultipartWeightEvidence(MultipartGgufPlan plan)
    {
        long bytes = 0;
        var missing = 0;
        foreach (var path in plan.EnumerateExpectedPaths())
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    missing++;
                    continue;
                }

                bytes = checked(bytes + info.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException)
            {
                missing++;
            }
        }

        return (bytes, missing);
    }

    private static double ParseFilenameParams(string name)
    {
        var match = ParamsRegex().Match(name);
        return match.Success && double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static string ParseFilenameQuant(string name)
    {
        var match = QuantRegex().Match(name);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : string.Empty;
    }

    [GeneratedRegex("""(?<!\d)(\d+(?:\.\d+)?)\s*[-_]?b(?![\w.])""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParamsRegex();

    [GeneratedRegex("""(Q\d(?:_K(?:_[MSL])?|_0)?|IQ\d\w*|F16|BF16)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuantRegex();
}
