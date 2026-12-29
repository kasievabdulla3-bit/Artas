using System.Runtime.InteropServices;
using Artas.Core.Errors;
using Artas.Perception.Contracts;
using SkiaSharp;

namespace Artas.Perception.Windows;

public sealed class WindowsScreenContextProvider : IScreenContextProvider
{
    internal const long MaxCaptureBytes = 64 * 1024 * 1024;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const int BiRgb = 0;

    public bool IsCaptureAvailable => OperatingSystem.IsWindows();

    public string? CaptureUnavailableReason => OperatingSystem.IsWindows()
        ? null
        : "Windows screenshot capture requires Microsoft Windows.";

    public Task<IScreenCaptureSession> StartCaptureAsync(ScreenCaptureConsent consent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consent);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCaptureAvailable)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, CaptureUnavailableReason ?? "Screenshot capture is unavailable.");
        }

        ValidateConsent(consent);
        return Task.FromResult<IScreenCaptureSession>(new WindowsCaptureSession(consent));
    }

    internal static void ValidateConsent(ScreenCaptureConsent consent)
    {
        if (consent.Scope is not (ScreenCaptureScope.FullScreen or ScreenCaptureScope.Region))
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Windows backend currently supports only explicit full-screen or bounded-region capture.");
        }

        if (string.IsNullOrWhiteSpace(consent.TargetDescription) || consent.ExpiresAtUtc <= DateTimeOffset.UtcNow || consent.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(10))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Screenshot consent must be explicit, current and bounded to at most ten minutes.");
        }

        if (consent.Scope == ScreenCaptureScope.FullScreen && consent.Region is not null)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Full-screen screenshot consent must not carry a region.");
        }

        if (consent.Scope == ScreenCaptureScope.Region)
        {
            var region = consent.Region;
            if (region is null || region.Width <= 0 || region.Height <= 0 || region.Width > 4096 || region.Height > 4096 || (long)region.Width * region.Height > 16_777_216)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Region screenshot consent requires a positive bounded region.");
            }
        }
    }

    internal static Task<ReadOnlyMemory<byte>> CapturePngAsync(ScreenCaptureConsent consent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var virtualX = GetSystemMetrics(SmXVirtualScreen);
        var virtualY = GetSystemMetrics(SmYVirtualScreen);
        var x = consent.Region?.X ?? virtualX;
        var y = consent.Region?.Y ?? virtualY;
        var width = consent.Region?.Width ?? GetSystemMetrics(SmCxVirtualScreen);
        var height = consent.Region?.Height ?? GetSystemMetrics(SmCyVirtualScreen);
        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("Windows reported an invalid virtual screen size.");
        }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Windows screen device context could not be opened.");
        }

        var memoryDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var oldObject = IntPtr.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memoryDc == IntPtr.Zero || bitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("Windows capture bitmap could not be allocated.");
            }

            oldObject = SelectObject(memoryDc, bitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SrcCopy | CaptureBlt))
            {
                throw new InvalidOperationException("Windows BitBlt screen capture failed.");
            }

            var stride = width * 4;
            var pixels = new byte[checked(stride * height)];
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BiRgb,
                },
                Colors = new uint[256],
            };
            if (GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref info, 0) == 0)
            {
                throw new InvalidOperationException("Windows capture pixels could not be read.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var data = SKData.CreateCopy(pixels);
            using var image = SKImage.FromPixels(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), data, stride);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            if (encoded is null || encoded.Size == 0 || encoded.Size > MaxCaptureBytes)
            {
                throw new InvalidDataException("Windows capture PNG is empty or oversized.");
            }

            return Task.FromResult<ReadOnlyMemory<byte>>(encoded.ToArray());
        }
        finally
        {
            if (oldObject != IntPtr.Zero)
            {
                _ = SelectObject(memoryDc, oldObject);
            }

            if (bitmap != IntPtr.Zero)
            {
                _ = DeleteObject(bitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                _ = DeleteDC(memoryDc);
            }

            _ = ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPixelsPerMeter;
        public int YPixelsPerMeter;
        public int ColorsUsed;
        public int ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public uint[] Colors;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] pixels, ref BitmapInfo info, uint usage);
}
