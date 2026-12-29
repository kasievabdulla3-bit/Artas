using Artas.Core.Paths;
using Microsoft.VisualBasic.FileIO;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class DeletePathToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("delete_path", "Delete a file or folder in an allowed user location after exact confirmation.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true);
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            EnsureNotRoot(request.TrustedRoot, fullPath);
        }
        if (UserFilePathResolver.IsUserScopeRoot(fullPath))
        {
            return Validation(ToolValidationResult.Blocked("Нельзя удалить домашнюю папку или корень системной папки пользователя.", fullPath));
        }

        ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(fullPath, 1000, cancellationToken);
        var measure = FileTreeSafety.Measure(fullPath, 1000, cancellationToken);
        var targetFingerprint = FileTreeSafety.Fingerprint(fullPath, 1000, cancellationToken);
        var reversible = OperatingSystem.IsWindows();
        var explanation = reversible
            ? $"Цель будет перемещена в корзину Windows. Элементов: {measure.Entries}; байт: {measure.Bytes}. Цель проверена точно."
            : $"Удаление необратимо. Элементов: {measure.Entries}; байт: {measure.Bytes}. Цель проверена точно.";
        return Validation(ToolValidationResult.RequiresConfirmation(explanation, fullPath, OperationFingerprint(targetFingerprint, fullPath), new ToolConfirmationFacts(fullPath, [fullPath], measure.Entries, measure.Bytes, true, true, reversible ? "Перемещение точной цели в корзину Windows." : "Необратимое удаление точной цели.", "Отмена не удаляет цель; изменения ещё не выполнялись.")));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true);
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            EnsureNotRoot(request.TrustedRoot, fullPath);
        }
        if (UserFilePathResolver.IsUserScopeRoot(fullPath))
        {
            return Result(ToolExecutionResult.Failed("Нельзя удалить домашнюю папку или корень системной папки пользователя.", fullPath));
        }

        ArtasReservedStateTreeGuard.EnsureTreeMutationAllowed(fullPath, 1000, cancellationToken);
        if (OperatingSystem.IsWindows())
        {
            if (Directory.Exists(fullPath))
            {
                FileTreeSafety.EnsureNoReparsePoints(fullPath, 1000, cancellationToken);
                FileSystem.DeleteDirectory(fullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            }
            else
            {
                FileSystem.DeleteFile(fullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            }

            return Result(ToolExecutionResult.Success($"Перемещено в корзину Windows: {fullPath}"));
        }

        if (Directory.Exists(fullPath))
        {
            FileTreeSafety.EnsureNoReparsePoints(fullPath, 1000, cancellationToken);
            Directory.Delete(fullPath, recursive: true);
        }
        else
        {
            File.Delete(fullPath);
        }

        return Result(ToolExecutionResult.Success($"Удалено: {fullPath}"));
    }
}
