using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CreateFolderToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("create_folder", "Create a folder in the selected project or a known user folder; relative commands default to Desktop.", ToolRiskLevel.LocalMutation, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"));
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            EnsureNotRoot(request.TrustedRoot, fullPath);
        }

        if (File.Exists(fullPath))
        {
            return Validation(ToolValidationResult.Blocked("На месте папки уже существует файл.", fullPath) with { AllowsRecoveryPlanning = true });
        }

        if (Directory.Exists(fullPath))
        {
            return Validation(ToolValidationResult.Allowed(fullPath));
        }

        return Validation(ToolValidationResult.Allowed(fullPath));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"));
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            EnsureNotRoot(request.TrustedRoot, fullPath);
        }

        if (File.Exists(fullPath))
        {
            return Result(ToolExecutionResult.Failed("На месте папки уже существует файл.", fullPath));
        }

        if (Directory.Exists(fullPath))
        {
            return Result(ToolExecutionResult.Success($"Папка уже существует: {fullPath}") with { OutputPaths = [fullPath], OutputIsComplete = true });
        }

        Directory.CreateDirectory(fullPath);
        return Result(ToolExecutionResult.Success($"Папка создана: {fullPath}") with { OutputPaths = [fullPath], OutputIsComplete = true });
    }
}
