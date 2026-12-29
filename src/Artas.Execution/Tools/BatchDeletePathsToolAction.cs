using Artas.Core.Errors;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class BatchDeletePathsToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("batch_delete_paths", "Irreversibly delete every path from a complete bounded scan-result set after one exact confirmation.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var operation = ResolveOperation(request, cancellationToken);
        var totalEntries = operation.Sources.Sum(static source => source.Entries);
        var totalBytes = operation.Sources.Sum(static source => source.Bytes);
        var fingerprintState = string.Join('\n', operation.Sources.Select(static source => source.Fingerprint));
        var targetPaths = operation.Sources.Select(static source => source.Source).ToArray();
        var preview = string.Join(" | ", operation.Sources.Take(3).Select(static source => ExternalTextSanitizer.SanitizeSingleLine(source.Source, 500)));
        if (operation.Sources.Length > 3)
        {
            preview += " | … +" + (operation.Sources.Length - 3);
        }

        return Validation(ToolValidationResult.RequiresConfirmation(
            $"Irreversible batch delete will delete exactly {operation.Sources.Length} scan result(s) ({totalEntries} item(s), {totalBytes} byte(s)). There is no undo. If a later item fails, earlier deletions are not rolled back. Targets: {preview}",
            string.Join('\n', targetPaths),
            OperationFingerprint(fingerprintState, operation.Sources.Length),
            new ToolConfirmationFacts(null, targetPaths, totalEntries, totalBytes, true, true, "Необратимое пакетное удаление точно перечисленных результатов сканирования.", "Отмена ничего не удаляет; изменения ещё не выполнялись.")));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = ResolveOperation(request, cancellationToken);
        var deleted = 0;
        string? failure = null;
        foreach (var source in operation.Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (source.IsDirectory)
                {
                    if (!Directory.Exists(source.Source))
                    {
                        failure = "Directory disappeared before mutation: " + source.Source;
                        break;
                    }

                    Directory.Delete(source.Source, recursive: true);
                }
                else
                {
                    if (!File.Exists(source.Source))
                    {
                        failure = "File disappeared before mutation: " + source.Source;
                        break;
                    }

                    File.Delete(source.Source);
                }

                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failure = ex.Message;
                break;
            }
        }

        if (failure is not null)
        {
            return Task.FromResult(ToolExecutionResult.Failed(
                $"Batch delete partially completed: {deleted}/{operation.Sources.Length} item(s) were irreversibly deleted; remaining items were not mutated.",
                "Stopped before remaining item(s): " + failure));
        }

        return Task.FromResult(ToolExecutionResult.Success($"Batch deleted {deleted} scan result(s).", "Deletion is irreversible; no undo metadata exists for delete operations."));
    }

    private static BatchDeleteOperation ResolveOperation(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        _ = RequireRoot(request);
        var sources = BatchPathInput.ResolveSources(request, "paths", cancellationToken);
        for (var outer = 0; outer < sources.Length; outer++)
        {
            for (var inner = outer + 1; inner < sources.Length; inner++)
            {
                if (IsWithin(sources[inner].Source, sources[outer].Source) || IsWithin(sources[outer].Source, sources[inner].Source))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch delete scan results contain nested paths; deleting both parent and child would make the batch order-dependent and was refused.", sources[inner].Source + " inside " + sources[outer].Source);
                }
            }
        }

        return new BatchDeleteOperation(sources);
    }

    private static bool IsWithin(string path, string ancestor)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullAncestor = Path.GetFullPath(ancestor).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(fullPath, fullAncestor, Artas.Core.Paths.TrustedRoot.PathComparison)
            || fullPath.StartsWith(fullAncestor + Path.DirectorySeparatorChar, Artas.Core.Paths.TrustedRoot.PathComparison);
    }

    private sealed record BatchDeleteOperation(BatchPathInput.BatchSourceSnapshot[] Sources);
}
