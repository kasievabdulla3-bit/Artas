using Artas.Core.Tools;
using Artas.Execution.Network;

namespace Artas.Execution.Tools;

public sealed class OpenUrlToolAction(IDesktopLauncher launcher) : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("open_url", "Open an explicit HTTP/HTTPS URL in the system browser without invoking a shell; local/private network navigation requires exact approval.", ToolRiskLevel.ExternalEffect, true, false, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!launcher.CanOpenUrls)
        {
            return ToolValidationResult.Blocked("No supported system URL opener is available on this desktop.");
        }

        if (!WebUrlSecurity.TryNormalize(RequiredString(request, "url"), out var uri, out var error))
        {
            return ToolValidationResult.Blocked(error!);
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed(uri!.AbsoluteUri);
        }

        var networkClass = await WebUrlSecurity.ClassifyAsync(uri!, cancellationToken).ConfigureAwait(false);
        if (networkClass == WebNetworkClass.Public)
        {
            return ToolValidationResult.Allowed(uri!.AbsoluteUri);
        }

        var explanation = networkClass == WebNetworkClass.LocalOrPrivate
            ? "This URL targets localhost, a private network address, or a non-public numeric host; opening it can trigger local network side effects."
            : "DNS could not verify that this URL is public; opening it requires exact approval because the browser may resolve it differently.";
        return ToolValidationResult.RequiresConfirmation(explanation, uri!.AbsoluteUri, OperationFingerprint("url", uri.AbsoluteUri, networkClass));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!WebUrlSecurity.TryNormalize(RequiredString(request, "url"), out var uri, out var error))
        {
            return Task.FromResult(ToolExecutionResult.Blocked(error!));
        }

        cancellationToken.ThrowIfCancellationRequested();
        launcher.OpenUrl(uri!);
        return Task.FromResult(ToolExecutionResult.Success($"Открыл ссылку: {uri!.AbsoluteUri}"));
    }
}
