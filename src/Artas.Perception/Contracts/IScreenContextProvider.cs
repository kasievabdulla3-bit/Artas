namespace Artas.Perception.Contracts;

public interface IScreenContextProvider
{
    bool IsCaptureAvailable { get; }

    string? CaptureUnavailableReason { get; }

    Task<IScreenCaptureSession> StartCaptureAsync(ScreenCaptureConsent consent, CancellationToken cancellationToken);
}
