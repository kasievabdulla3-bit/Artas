using Artas.Perception.Contracts;
using SkiaSharp;

namespace Artas.Perception;

public static class PngVisualChangeComparer
{
    public static VisualChangeComparison Compare(ReadOnlyMemory<byte> beforePng, ReadOnlyMemory<byte> afterPng)
    {
        using var before = Decode(beforePng);
        using var after = Decode(afterPng);
        if (before is null || after is null)
        {
            return new VisualChangeComparison(false, false, 0, 0, 0, 0, 0, "One of the capture buffers could not be decoded as a supported PNG image.");
        }

        if (before.Width != after.Width || before.Height != after.Height)
        {
            return new VisualChangeComparison(true, false, before.Width, before.Height, 0, 0, 0, $"Capture dimensions changed from {before.Width}x{before.Height} to {after.Width}x{after.Height}.");
        }

        var differentPixels = 0;
        long channelDeltaSum = 0;
        for (var y = 0; y < before.Height; y++)
        {
            for (var x = 0; x < before.Width; x++)
            {
                var left = before.GetPixel(x, y);
                var right = after.GetPixel(x, y);
                var red = Math.Abs(left.Red - right.Red);
                var green = Math.Abs(left.Green - right.Green);
                var blue = Math.Abs(left.Blue - right.Blue);
                if (red != 0 || green != 0 || blue != 0)
                {
                    differentPixels++;
                }

                channelDeltaSum += red + green + blue;
            }
        }

        var pixelCount = (double)before.Width * before.Height;
        return new VisualChangeComparison(
            true,
            true,
            before.Width,
            before.Height,
            differentPixels,
            pixelCount == 0 ? 0 : differentPixels / pixelCount,
            pixelCount == 0 ? 0 : channelDeltaSum / (pixelCount * 3),
            null);
    }

    private static SKBitmap? Decode(ReadOnlyMemory<byte> png)
    {
        try
        {
            return SKBitmap.Decode(png.ToArray());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
