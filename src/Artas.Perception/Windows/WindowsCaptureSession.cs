using Artas.Core.Errors;
using Artas.Perception.Contracts;

namespace Artas.Perception.Windows;

internal sealed class WindowsCaptureSession : IScreenCaptureSession
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private bool _disposed;

    public WindowsCaptureSession(ScreenCaptureConsent consent)
    {
        Consent = consent;
    }

    public ScreenCaptureConsent Consent { get; }

    public async Task<ReadOnlyMemory<byte>> CapturePngAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Consent.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Screenshot consent expired before capture.");
        }

        var bytes = await WindowsScreenContextProvider.CapturePngAsync(Consent, cancellationToken).ConfigureAwait(false);
        if (bytes.Length < PngSignature.Length || bytes.Length > WindowsScreenContextProvider.MaxCaptureBytes)
        {
            throw new InvalidDataException("Windows capture produced an empty or oversized screenshot.");
        }

        if (!bytes.Span[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            throw new InvalidDataException("Windows capture did not produce a PNG screenshot.");
        }

        return bytes;
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return ValueTask.CompletedTask;
    }
}
