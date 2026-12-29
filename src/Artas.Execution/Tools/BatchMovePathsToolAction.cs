using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class BatchMovePathsToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("batch_move_paths", "Move every path from a complete bounded scan-result set into an exact existing folder after one exact confirmation.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var operation = ResolveOperation(request, cancellationToken);
        var totalEntries = operation.Sources.Sum(static source => source.Entries);
        var totalBytes = operation.Sources.Sum(static source => source.Bytes);
        var fingerprintState = string.Join('\n', operation.Sources.Select(static source => source.Fingerprint))
            + "\n"
            + string.Join('\n', operation.Targets.Select(MissingTargetFingerprint));
        var targetPaths = operation.Sources.Select(static source => source.Source)
            .Concat(operation.Targets)
            .ToArray();
        var preview = string.Join(" | ", operation.Sources.Take(3).Select(static source => ExternalTextSanitizer.SanitizeSingleLine(source.Source, 500)));
        if (operation.Sources.Length > 3)
        {
            preview += " | … +" + (operation.Sources.Length - 3);
        }

        return Validation(ToolValidationResult.RequiresConfirmation(
            $"Batch move will move exactly {operation.Sources.Length} scan result(s) into {ExternalTextSanitizer.SanitizeSingleLine(operation.Destination, 700)} without overwrite ({totalEntries} item(s), {totalBytes} byte(s)). If a later item fails, earlier moves are not automatically rolled back. Sources: {preview}",
            string.Join('\n', targetPaths),
            OperationFingerprint(fingerprintState, operation.Destination, operation.Sources.Length),
            new ToolConfirmationFacts(operation.Destination, targetPaths, totalEntries, totalBytes, false, true, "Пакетное перемещение изменит расположение точно перечисленных результатов сканирования без overwrite.", "Отмена не перемещает элементы; изменения ещё не выполнялись.")));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = ResolveOperation(request, cancellationToken);
        var mover = new MovePathToolAction();
        var moved = 0;
        string? failure = null;
        for (var index = 0; index < operation.Sources.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = operation.Sources[index];
            var target = operation.Targets[index];
            if (File.Exists(target) || Directory.Exists(target))
            {
                failure = "Target appeared before mutation; overwrite is forbidden: " + target;
                break;
            }

            var singleRequest = new ToolExecutionRequest(
                new Core.Routing.FastIntent("move_path", new Dictionary<string, object?>
                {
                    ["source"] = source.Source,
                    ["destination"] = target,
                }, .95),
                request.TrustedRoot,
                Approval: null,
                request.Origin,
                request.StepOutputTextArguments);
            var result = await mover.ExecuteAsync(singleRequest, cancellationToken).ConfigureAwait(false);
            if (result.Status != ToolExecutionStatus.Success)
            {
                failure = result.Message + (string.IsNullOrWhiteSpace(result.UserFacingDetail) ? string.Empty : " — " + result.UserFacingDetail);
                break;
            }

            moved++;
        }

        var detail = $"Batch move completed {moved}/{operation.Sources.Length} move(s); earlier moves are not automatically rolled back.";
        if (failure is not null)
        {
            detail += " Stopped before remaining item(s): " + failure;
            return ToolExecutionResult.Failed($"Batch move partially completed: {moved}/{operation.Sources.Length} item(s) were moved; remaining items were not mutated.", detail);
        }

        return ToolExecutionResult.Success($"Batch moved {moved} scan result(s) into {operation.Destination}.", detail);
    }

    private static BatchMoveOperation ResolveOperation(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        if (!OptionalBoolean(request, "destination_is_directory"))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch move requires destination_is_directory:true so a missing or ambiguous destination cannot be treated as a file target.");
        }

        var sources = BatchPathInput.ResolveSources(request, "sources", cancellationToken);
        var destination = SafePathResolver.ResolveWithin(root, RequiredString(request, "destination"), mustExist: true);
        if (!Directory.Exists(destination))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch move destination is not an existing directory.", destination);
        }

        ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(destination, 1000, cancellationToken);
        for (var outer = 0; outer < sources.Length; outer++)
        {
            for (var inner = outer + 1; inner < sources.Length; inner++)
            {
                if (IsWithin(sources[inner].Source, sources[outer].Source) || IsWithin(sources[outer].Source, sources[inner].Source))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch move scan results contain nested paths; moving both parent and child would make the batch order-dependent and was refused.", sources[inner].Source + " inside " + sources[outer].Source);
                }
            }
        }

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
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch move scan results have duplicate target filenames inside the destination; overwrite or silent renaming is forbidden.", target);
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Batch move destination already exists; overwrite is forbidden.", target);
            }

            if (Directory.Exists(source) && IsWithin(target, source))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Cannot batch-move a folder into itself.", target);
            }

            targets[index] = target;
        }

        return new BatchMoveOperation(sources, destination, targets);
    }

    private static bool IsWithin(string path, string ancestor)
    {
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullAncestor = Path.GetFullPath(ancestor).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(fullPath, fullAncestor, TrustedRoot.PathComparison)
            || fullPath.StartsWith(fullAncestor + Path.DirectorySeparatorChar, TrustedRoot.PathComparison);
    }

    private sealed record BatchMoveOperation(BatchPathInput.BatchSourceSnapshot[] Sources, string Destination, string[] Targets);
}
