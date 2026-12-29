using Artas.AI.Contracts;
namespace Artas.Engine;

// The project service still owns attachment validation, conversation history and proposed edits.
internal sealed class DesktopProjectProvider(IReasoningProvider fallback):IReasoningProvider
{
    public static readonly AsyncLocal<Func<ReasoningRequest,CancellationToken,Task<ReasoningResponse>>?> Choice = new();
    public ReasoningMode Mode=>fallback.Mode;
    public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request,CancellationToken ct)
        => Choice.Value is {} route?route(request,ct):fallback.CompleteAsync(request,ct);
}
