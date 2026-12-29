using Artas.Execution.Tools;
using Artas.Perception.Contracts;
using SkiaSharp;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class CoordinateInputVisualVerifierTests
{
    [Fact]
    public async Task VerificationCapturesBoundedRegionAroundCoordinateAndReportsMeasuredChange()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4, (1, 1, SKColors.Black)));
        var verifier = new CoordinateInputVisualVerifier(provider, settleDelayMilliseconds: 1);
        var ran = false;

        var observation = await verifier.ObserveAsync(500, 300, _ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(ran);
        Assert.True(observation.WasAttempted);
        Assert.Contains("1 of 16 differing pixels", observation.Detail);
        Assert.Contains("not semantic proof", observation.Detail);
        Assert.Equal(ScreenCaptureScope.Region, provider.Consent?.Scope);
        Assert.Equal(new ScreenCaptureRegion(420, 220, 160, 160), provider.Consent?.Region);
        Assert.Equal(2, provider.CaptureCount);
        Assert.True(provider.Disposed);
    }

    [Fact]
    public async Task ScreenEdgeRegionIsShiftedIntoNonnegativeBoundsWithoutExpandingScope()
    {
        var provider = new FakeScreenContextProvider(Png(4, 4), Png(4, 4));
        var verifier = new CoordinateInputVisualVerifier(provider, settleDelayMilliseconds: 1);

        await verifier.ObserveAsync(0, 20, _ => Task.CompletedTask, CancellationToken.None);

        Assert.Equal(new ScreenCaptureRegion(0, 0, 80, 100), provider.Consent?.Region);
    }

    [Fact]
    public async Task MissingCaptureBackendStillExecutesApprovedOperationWithoutVerification()
    {
        var verifier = new CoordinateInputVisualVerifier(null, settleDelayMilliseconds: 1);
        var ran = false;

        var observation = await verifier.ObserveAsync(500, 300, _ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(ran);
        Assert.False(observation.WasAttempted);
        Assert.Equal(string.Empty, observation.Detail);
    }

    [Fact]
    public async Task FailedBeforeCaptureDoesNotBlockApprovedOperationAndIsDisposed()
    {
        var provider = new FakeScreenContextProvider(new InvalidDataException("capture broke"));
        var verifier = new CoordinateInputVisualVerifier(provider, settleDelayMilliseconds: 1);
        var ran = false;

        var observation = await verifier.ObserveAsync(500, 300, _ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, CancellationToken.None);

        Assert.True(ran);
        Assert.True(observation.WasAttempted);
        Assert.Contains("capture broke", observation.Detail);
        Assert.Contains("No image was retained or transmitted", observation.Detail);
        Assert.True(provider.Disposed);
    }

    private static byte[] Png(int width, int height, params (int X, int Y, SKColor Color)[] changedPixels)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        foreach (var (x, y, color) in changedPixels)
        {
            bitmap.SetPixel(x, y, color);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class FakeScreenContextProvider : IScreenContextProvider, IAsyncDisposable
    {
        private readonly Queue<object> _captures;
        private FakeSession? _session;

        public FakeScreenContextProvider(params object[] captures)
        {
            _captures = new Queue<object>(captures);
        }

        public bool IsCaptureAvailable => true;
        public string? CaptureUnavailableReason => null;
        public ScreenCaptureConsent? Consent { get; private set; }
        public int CaptureCount { get; private set; }
        public bool Disposed => _session?.Disposed == true;

        public Task<IScreenCaptureSession> StartCaptureAsync(ScreenCaptureConsent consent, CancellationToken cancellationToken)
        {
            Consent = consent;
            _session = new FakeSession(consent, this);
            return Task.FromResult<IScreenCaptureSession>(_session);
        }

        private object NextCapture() => _captures.Count == 0 ? throw new InvalidDataException("no capture left") : _captures.Dequeue();

        public async ValueTask DisposeAsync()
        {
            if (_session is not null)
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
        }

        private sealed class FakeSession(ScreenCaptureConsent consent, FakeScreenContextProvider owner) : IScreenCaptureSession
        {
            public ScreenCaptureConsent Consent { get; } = consent;
            public bool Disposed { get; private set; }

            public Task<ReadOnlyMemory<byte>> CapturePngAsync(CancellationToken cancellationToken)
            {
                owner.CaptureCount++;
                var capture = owner.NextCapture();
                if (capture is Exception exception)
                {
                    throw exception;
                }

                return Task.FromResult<ReadOnlyMemory<byte>>((byte[])capture);
            }

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
