namespace Artas.Perception.Contracts;

public interface IScreenCaptureSession : IAsyncDisposable
{
    ScreenCaptureConsent Consent { get; }

    Task<ReadOnlyMemory<byte>> CapturePngAsync(CancellationToken cancellationToken);
}
