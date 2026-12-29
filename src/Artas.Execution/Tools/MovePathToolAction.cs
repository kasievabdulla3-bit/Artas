using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class MovePathToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("move_path", "Move or rename inside the trusted project root without overwrite.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (_, source, target) = CopyPathToolAction.ResolveEndpoints(request, cancellationToken);
        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return Validation(ToolValidationResult.Allowed($"{source} -> {target}"));
        }

        var measure = FileTreeSafety.Measure(source, 1000, cancellationToken);
        var sourceFingerprint = FileTreeSafety.Fingerprint(source, 1000, cancellationToken);

        return Validation(ToolValidationResult.RequiresConfirmation($"Move will change the exact validated source location ({measure.Entries} item(s), {measure.Bytes} byte(s)) without overwriting existing targets.", $"{source} -> {target}", OperationFingerprint($"{sourceFingerprint}|{MissingTargetFingerprint(target)}", source, target), new ToolConfirmationFacts($"{source} -> {target}", [source, target], measure.Entries, measure.Bytes, false, true, "Перемещение изменит расположение точной проверенной цели без overwrite.", "Отмена не перемещает цель; изменения ещё не выполнялись.")));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (_, source, target) = CopyPathToolAction.ResolveEndpoints(request, cancellationToken);
        var isFile = File.Exists(source);
        var isDirectory = Directory.Exists(source);
        if (!isFile && !isDirectory)
        {
            return ToolExecutionResult.Failed("Исходный файл или папка исчезли до перемещения.", source);
        }

        var parent = Path.GetDirectoryName(target)!;
        string? staging = null;
        try
        {
            Directory.CreateDirectory(parent);
            if (isFile)
            {
                File.Move(source, target, overwrite: false);
            }
            else if (SameVolume(source, target))
            {
                Directory.Move(source, target);
            }
            else
            {
                staging = Path.Combine(parent, ".artas-move-" + Guid.NewGuid().ToString("N"));
                FileTreeSafety.EnsureNoReparsePoints(source, 1000, cancellationToken);
                await CopyPathToolAction.CopyDirectoryAsync(source, staging, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Move(staging, target);
                staging = null;
                if (OperatingSystem.IsWindows())
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(source, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                else
                {
                    Directory.Delete(source, recursive: true);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (staging is not null && Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }

            return ToolExecutionResult.Failed("Перемещение безопасно не выполнено.", ex.Message);
        }

        return ToolExecutionResult.Success($"Перемещено: {source} -> {target}");
    }

    private static bool SameVolume(string source, string target) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(target)), TrustedRoot.PathComparison);
}
