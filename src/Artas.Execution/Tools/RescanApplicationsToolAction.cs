using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Applications;

namespace Artas.Execution.Tools;

public sealed class RescanApplicationsToolAction(ApplicationCatalog catalog, IDesktopLauncher launcher) : IToolAction
{
    public ToolDefinition Definition { get; } = new("rescan_apps", "Rebuild the local installed-application index from bounded desktop/custom application locations without executing applications.", ToolRiskLevel.LocalMutation, false, true, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed(catalog.IndexFilePath));

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await catalog.RescanAsync(launcher, cancellationToken).ConfigureAwait(false);
            if (!result.Success && result.Count == 0)
            {
                return ToolExecutionResult.Failed(result.Error ?? "Application index scan failed safely.");
            }

            var suffix = result.Error is null ? string.Empty : " Warning: " + result.Error;
            return ToolExecutionResult.Success(
                $"Application index rebuilt: {result.Count} application(s).",
                $"desktop files scanned: {result.ScannedFiles}; index: {ExternalTextSanitizer.SanitizeSingleLine(catalog.IndexFilePath, 500)}.{suffix} The index is evidence for resolution only; desktop entries are reread and revalidated before launch.");
        }
        catch (OperationCanceledException)
        {
            return ToolExecutionResult.Cancelled();
        }
    }
}
