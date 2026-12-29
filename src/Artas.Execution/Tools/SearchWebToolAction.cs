using Artas.Core.Privacy;
using Artas.Core.Tools;
using Artas.Execution.Network;

namespace Artas.Execution.Tools;

public sealed class SearchWebToolAction(IDesktopLauncher launcher) : TrustedFileToolAction
{
    private const int MaxQueryChars = 300;

    public override ToolDefinition Definition { get; } = new("search_web", "Open one explicit public web search in the system browser without shell execution or hidden file/context upload.", ToolRiskLevel.ExternalEffect, true, false, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!launcher.CanOpenUrls)
        {
            return ToolValidationResult.Blocked("No supported system URL opener is available on this desktop.");
        }

        if (!TryBuildSearchUri(RequiredString(request, "query"), out var uri, out var error))
        {
            return ToolValidationResult.Blocked(error!);
        }

        var networkClass = await WebUrlSecurity.ClassifyAsync(uri!, cancellationToken).ConfigureAwait(false);
        if (networkClass == WebNetworkClass.Public)
        {
            return ToolValidationResult.Allowed(uri!.AbsoluteUri);
        }

        return ToolValidationResult.RequiresConfirmation(
            "The search provider endpoint is local/private or could not be DNS-verified; opening the search may reach a different network target.",
            uri!.AbsoluteUri,
            OperationFingerprint("web-search", uri.AbsoluteUri, networkClass));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryBuildSearchUri(RequiredString(request, "query"), out var uri, out var error))
        {
            return Task.FromResult(ToolExecutionResult.Blocked(error!));
        }

        cancellationToken.ThrowIfCancellationRequested();
        launcher.OpenUrl(uri!);
        return Task.FromResult(ToolExecutionResult.Success("Opened web search in the system browser.", uri!.AbsoluteUri));
    }

    internal static bool TryBuildSearchUri(string value, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
        var query = string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (query.Length < 2 || query.Length > MaxQueryChars || query.Any(character => char.IsControl(character) || character == '\x7f'))
        {
            error = "Search query must be 2–300 visible characters without control characters.";
            return false;
        }

        if (PrivacyGateway.Scan(query).Count != 0)
        {
            error = "The search query appears to contain secret material; Artas does not transmit secrets to a search provider.";
            return false;
        }

        return WebUrlSecurity.TryNormalize("https://www.bing.com/search?q=" + Uri.EscapeDataString(query), out uri, out error);
    }
}
