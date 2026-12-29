using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

internal static class BatchPathInput
{
    internal const int MaxBatchPaths = 30;
    internal const int MaxTotalEntries = 10_000;
    internal const long MaxTotalBytes = 512L * 1024 * 1024;

    internal static string[] ReadPathSet(ToolExecutionRequest request, string argumentName)
    {
        if (!request.Intent.Arguments.TryGetValue(argumentName, out var value) || value is not IEnumerable<string> values)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch file action requires a resolved bounded scan-result path set; direct manually typed path lists are not accepted.", argumentName);
        }

        var paths = values.ToArray();
        if (paths.Length == 0 || paths.Length > MaxBatchPaths)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch file action is outside the bounded 1-" + MaxBatchPaths + " path limit.");
        }

        if (paths.Any(path => string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch file action received an invalid scan-result path.");
        }

        var comparer = TrustedRoot.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (paths.Distinct(comparer).Count() != paths.Length)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch file action received duplicate scan-result paths; mutation was refused.");
        }

        return paths;
    }

    internal static BatchSourceSnapshot[] ResolveSources(ToolExecutionRequest request, string argumentName, CancellationToken cancellationToken)
    {
        var root = TrustedFileToolActionAccess.RequireRoot(request);
        var paths = ReadPathSet(request, argumentName);
        var result = new BatchSourceSnapshot[paths.Length];
        var totalEntries = 0;
        long totalBytes = 0;
        for (var index = 0; index < paths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = SafePathResolver.ResolveWithin(root, paths[index], mustExist: true);
            TrustedFileToolActionAccess.EnsureNotRoot(root, source);
            ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(source, 1000, cancellationToken);
            var measure = FileTreeSafety.Measure(source, 1000, cancellationToken);
            var fingerprint = FileTreeSafety.Fingerprint(source, 1000, cancellationToken);
            totalEntries += measure.Entries;
            totalBytes += measure.Bytes;
            if (totalEntries > MaxTotalEntries || totalBytes > MaxTotalBytes)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch file action exceeds the bounded total validation size; it was refused instead of partially validated.", source);
            }

            result[index] = new BatchSourceSnapshot(source, Directory.Exists(source), measure.Entries, measure.Bytes, fingerprint);
        }

        return result;
    }

    internal sealed record BatchSourceSnapshot(string Source, bool IsDirectory, int Entries, long Bytes, string Fingerprint);
}

internal static class TrustedFileToolActionAccess
{
    internal static TrustedRoot RequireRoot(ToolExecutionRequest request) =>
        request.TrustedRoot ?? throw new ArtasException(ArtasErrorCode.TrustedRootInvalid, "Действие с файлом требует явно указанной доверенной папки проекта.");

    internal static void EnsureNotRoot(TrustedRoot root, string fullPath)
    {
        if (TrustedRoot.PathsEqual(root.FullPath, fullPath))
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, "The trusted project root itself cannot be mutated by this file action.", fullPath);
        }
    }
}
