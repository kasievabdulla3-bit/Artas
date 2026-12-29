namespace Artas.AI.Contracts;

public interface IReasoningProvider
{
    ReasoningMode Mode { get; }

    Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken);
}
