using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class BatchCopyPathsToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("batch_copy_paths", "Copy every path from a complete bounded scan-result set into an exact existing folder after one exact confirmation.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var operation = ResolveOperation(request, cancellationToken);
        var copy = new CopyPathToolAction();
        var singleFingerprints = new List<string>(operation.Sources.Length);
        for (var index = 0; index < operation.Sources.Length; index++)
        {
            var validation = await copy.ValidateAsync(SingleCopyRequest(request, operation.Sources[index].Source, operation.Destination), cancellationToken).ConfigureAwait(false);
            if (validation.Status == ToolValidationStatus.Blocked)
            {
                return ToolValidationResult.Blocked("Batch copy item " + (index + 1) + " failed validation: " + validation.Explanation, validation.ExactTarget);
            }

            if (validation.ApprovalFingerprint is null)
            {
                return ToolValidationResult.Blocked("Batch copy item " + (index + 1) + " did not produce exact approval evidence; the batch was refused.", operation.Sources[index].Source);
            }

            singleFingerprints.Add(validation.ApprovalFingerprint);
        }

        var totalEntries = operation.Sources.Sum(static source => source.Entries);
        var totalBytes = operation.Sources.Sum(static source => source.Bytes);
        var targetPaths = operation.Sources.Select(static source => source.Source)
            .Concat(operation.Targets)
            .ToArray();
        var preview = string.Join(" | ", operation.Sources.Take(3).Select(static source => ExternalTextSanitizer.SanitizeSingleLine(source.Source, 500)));
        if (operation.Sources.Length > 3)
        {
            preview += " | … +" + (operation.Sources.Length - 3);
        }

        return ToolValidationResult.RequiresConfirmation(
            $"Batch copy will copy exactly {operation.Sources.Length} scan result(s) into {ExternalTextSanitizer.SanitizeSingleLine(operation.Destination, 700)} without overwrite ({totalEntries} item(s), {totalBytes} byte(s)). Write-ahead undo metadata is recorded separately before each copied item; if a later item fails, earlier copies are not automatically rolled back. Sources: {preview}",
            string.Join('\n', targetPaths),
            OperationFingerprint(string.Join('\n', singleFingerprints), operation.Destination, operation.Sources.Length),
            new ToolConfirmationFacts(operation.Destination, targetPaths, totalEntries, totalBytes, false, true, "Пакетное копирование создаст копии точно перечисленных результатов сканирования без overwrite; undo-метаданные записываются перед каждой копией.", "Отмена ничего не копирует; изменения ещё не выполнялись."));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = ResolveOperation(request, cancellationToken);
        var copy = new CopyPathToolAction();
        var copied = 0;
        string? failure = null;
        for (var index = 0; index < operation.Sources.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await copy.ExecuteAsync(SingleCopyRequest(request, operation.Sources[index].Source, operation.Destination), cancellationToken).ConfigureAwait(false);
                if (result.Status != ToolExecutionStatus.Success)
                {
                    failure = result.Message + (string.IsNullOrWhiteSpace(result.UserFacingDetail) ? string.Empty : " — " + result.UserFacingDetail);
                    break;
                }

                copied++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is ArtasException or IOException or UnauthorizedAccessException)
            {
                failure = ex.Message;
                break;
            }
        }

        var detail = $"Batch copy completed {copied}/{operation.Sources.Length} copy operation(s). Each completed item has separate write-ahead copy undo metadata; repeated «отмени копирование» commands can remove unchanged copies conservatively.";
        if (failure is not null)
        {
            detail += " Stopped before remaining item(s): " + failure;
            return ToolExecutionResult.Failed($"Batch copy partially completed: {copied}/{operation.Sources.Length} item(s) were copied; remaining items were not mutated.", detail);
        }

        return ToolExecutionResult.Success($"Batch copied {copied} scan result(s) into {operation.Destination}.", detail);
    }

    private static ToolExecutionRequest SingleCopyRequest(ToolExecutionRequest batchRequest, string source, string destination) =>
        new(
            new Core.Routing.FastIntent("copy_path", new Dictionary<string, object?>
            {
                ["source"] = source,
                ["destination"] = destination,
                ["destination_is_directory"] = true,
            }, .95),
            batchRequest.TrustedRoot,
            Approval: null,
            batchRequest.Origin,
            batchRequest.StepOutputTextArguments);

    private static BatchCopyOperation ResolveOperation(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        if (!OptionalBoolean(request, "destination_is_directory"))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch copy requires destination_is_directory:true so a missing or ambiguous destination cannot be treated as a file target.");
        }

        var sources = BatchPathInput.ResolveSources(request, "sources", cancellationToken);
        var destination = SafePathResolver.ResolveWithin(root, RequiredString(request, "destination"), mustExist: true);
        if (!Directory.Exists(destination))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch copy destination is not an existing directory.", destination);
        }

        ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(destination, 1000, cancellationToken);
        var targets = new string[sources.Length];
        var targetComparer = TrustedRoot.PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seenTargets = new HashSet<string>(targetComparer);
        for (var index = 0; index < sources.Length; index++)
        {
            var source = sources[index].Source;
            var target = SafePathResolver.ResolveWithin(root, Path.Combine(destination, Path.GetFileName(source))).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            EnsureNotRoot(root, target);
            if (!seenTargets.Add(target))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch copy scan results have duplicate target filenames inside the destination; overwrite or silent renaming is forbidden.", target);
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch copy destination already exists; overwrite is forbidden.", target);
            }

            if (Directory.Exists(source) && IsWithin(target, source))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Cannot batch-copy a folder into itself.", target);
            }

            targets[index] = target;
        }

        return new BatchCopyOperation(sources, destination, targets);
    }

    private static bool IsWithin(string path, string ancestor)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullAncestor = Path.GetFullPath(ancestor).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(fullPath, fullAncestor, TrustedRoot.PathComparison)
            || fullPath.StartsWith(fullAncestor + Path.DirectorySeparatorChar, TrustedRoot.PathComparison);
    }

    private sealed record BatchCopyOperation(BatchPathInput.BatchSourceSnapshot[] Sources, string Destination, string[] Targets);
}
