using System.ComponentModel;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class OpenFolderToolAction(IDesktopLauncher launcher) : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("open_folder", "Open a user/project folder in the system file manager.", ToolRiskLevel.ExternalEffect, false, false, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!launcher.CanOpenPaths)
        {
            return Validation(ToolValidationResult.Blocked("No supported system file opener is available on this desktop."));
        }

        var fullPath = ResolveFolder(request);
        if (!Directory.Exists(fullPath))
        {
            return Validation(ToolValidationResult.Blocked("Папка не существует.", fullPath));
        }

        return Validation(ToolValidationResult.Allowed(fullPath));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveFolder(request);
        if (!Directory.Exists(fullPath))
        {
            return Result(ToolExecutionResult.Blocked("Папка не существует.", fullPath));
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            launcher.OpenPath(fullPath);
            return Result(ToolExecutionResult.Success($"Открыл папку: {fullPath}"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return Result(ToolExecutionResult.Failed("Системное открытие папки не сработало.", ex.Message));
        }
    }

    private static string ResolveFolder(ToolExecutionRequest request)
    {
        var input = RequiredString(request, "path");
        if (KnownUserFolders.TryResolveAliasedPath(input, out var knownPath) && knownPath is not null)
        {
            SensitivePathGuard.EnsureNotSensitive(knownPath);
            return request.TrustedRoot?.OperatorFolders is null ? knownPath : ResolveOpenPath(request, knownPath);
        }

        return ResolveOpenPath(request, input);
    }
}
