using System.Globalization;
using Artas.Core.Errors;
using Artas.Perception;
using Artas.Perception.Contracts;

namespace Artas.Execution.Tools;

public sealed class CoordinateInputVisualVerifier
{
    public const int RegionSize = 160;
    public const string ConsentDisclosure = " После подтверждения Artas попробует захватить небольшую область экрана до 160×160 пикселей вокруг целевой точки до и после ввода, сравнить её локально в памяти и сразу отбросить; изображение не записывается в файл и не передаётся. Изменения пикселей — только техническое доказательство, а не доказательство смыслового эффекта.";

    private readonly IScreenContextProvider? _screenContextProvider;
    private readonly int _settleDelayMilliseconds;

    public CoordinateInputVisualVerifier(IScreenContextProvider? screenContextProvider, int settleDelayMilliseconds = 250)
    {
        _screenContextProvider = screenContextProvider;
        _settleDelayMilliseconds = Math.Clamp(settleDelayMilliseconds, 0, 2000);
    }

    public bool IsCaptureAvailable => _screenContextProvider?.IsCaptureAvailable == true;

    public bool IsCaptureAvailableFor(int x, int y) => IsCaptureAvailable && x >= 0 && y >= 0;

    public static string AppendObservation(string detail, CoordinateVisualObservation observation) =>
        string.IsNullOrWhiteSpace(observation.Detail) ? detail : detail + " " + observation.Detail;

    public async Task<CoordinateVisualObservation> ObserveAsync(int x, int y, Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (!IsCaptureAvailableFor(x, y))
        {
            await operation(cancellationToken).ConfigureAwait(false);
            return CoordinateVisualObservation.NotAttempted;
        }

        var preparation = await TryCaptureBeforeAsync(x, y, cancellationToken).ConfigureAwait(false);
        if (preparation.Session is null)
        {
            await operation(cancellationToken).ConfigureAwait(false);
            return CoordinateVisualObservation.Unavailable(preparation.Error ?? "capture could not be started");
        }

        try
        {
            await operation(cancellationToken).ConfigureAwait(false);
            if (_settleDelayMilliseconds > 0)
            {
                await Task.Delay(_settleDelayMilliseconds, cancellationToken).ConfigureAwait(false);
            }

            ReadOnlyMemory<byte> after;
            try
            {
                after = await preparation.Session.CapturePngAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpectedCaptureException(ex))
            {
                return CoordinateVisualObservation.Unavailable("post-injection capture failed: " + CaptureMessage(ex));
            }

            VisualChangeComparison comparison;
            try
            {
                comparison = PngVisualChangeComparer.Compare(preparation.Before, after);
            }
            catch (Exception ex) when (ex is TypeInitializationException or DllNotFoundException or InvalidOperationException)
            {
                return CoordinateVisualObservation.Unavailable("local PNG comparison backend was unavailable");
            }

            return CoordinateVisualObservation.Completed(x, y, comparison);
        }
        finally
        {
            await preparation.Session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<(IScreenCaptureSession? Session, ReadOnlyMemory<byte> Before, string? Error)> TryCaptureBeforeAsync(int x, int y, CancellationToken cancellationToken)
    {
        IScreenCaptureSession? session = null;
        try
        {
            var consent = new ScreenCaptureConsent(ScreenCaptureScope.Region, "coordinate-input-visual-verification", DateTimeOffset.UtcNow.AddMinutes(1))
            {
                Region = new ScreenCaptureRegion(
                    Math.Max(0, x - (RegionSize / 2)),
                    Math.Max(0, y - (RegionSize / 2)),
                    Math.Min(RegionSize, x + (RegionSize / 2)),
                    Math.Min(RegionSize, y + (RegionSize / 2))),
            };
            session = await _screenContextProvider!.StartCaptureAsync(consent, cancellationToken).ConfigureAwait(false);
            var before = await session.CapturePngAsync(cancellationToken).ConfigureAwait(false);
            return (session, before, null);
        }
        catch (Exception ex) when (IsExpectedCaptureException(ex))
        {
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            return (null, default, CaptureMessage(ex));
        }
    }

    private static bool IsExpectedCaptureException(Exception ex) =>
        ex is ArtasException or InvalidOperationException or InvalidDataException or TimeoutException or IOException or UnauthorizedAccessException;

    private static string CaptureMessage(Exception ex) =>
        ex is ArtasException artas ? artas.UserMessage : ex.Message;

    public sealed record CoordinateVisualObservation(bool WasAttempted, string Detail)
    {
        public static CoordinateVisualObservation NotAttempted { get; } = new(false, string.Empty);

        public static CoordinateVisualObservation Unavailable(string diagnostic) =>
            new(true, "Local visual verification was unavailable: " + diagnostic + " No image was retained or transmitted.");

        public static CoordinateVisualObservation Completed(int x, int y, VisualChangeComparison comparison)
        {
            if (!comparison.IsAvailable)
            {
                return Unavailable(comparison.Diagnostic ?? "capture buffers could not be compared");
            }

            if (!comparison.DimensionsMatch)
            {
                return new CoordinateVisualObservation(true, $"Local visual verification could not compare equal regions because {comparison.Diagnostic} Treat this as inconclusive pixel evidence rather than semantic proof; no image was retained or transmitted.");
            }

            var total = comparison.Width * comparison.Height;
            var invariant = CultureInfo.InvariantCulture;
            var measurement = comparison.DifferentPixels == 0
                ? $"detected no differing pixels in the captured {comparison.Width}x{comparison.Height} region at the two capture moments"
                : $"detected {comparison.DifferentPixels.ToString(invariant)} of {total.ToString(invariant)} differing pixels ({(comparison.ChangedPixelRatio * 100).ToString("0.###", invariant)}%, mean RGB delta {comparison.MeanAbsoluteChannelDelta.ToString("0.##", invariant)}) in the captured {comparison.Width}x{comparison.Height} region";
            return new CoordinateVisualObservation(true, "Local visual verification around " + x.ToString(invariant) + "," + y.ToString(invariant) + " " + measurement + ". This is metadata-only pixel evidence, not semantic proof: unrelated animation/cursor movement can cause differences, effects outside the region are invisible, and no image was retained or transmitted.");
        }
    }
}
