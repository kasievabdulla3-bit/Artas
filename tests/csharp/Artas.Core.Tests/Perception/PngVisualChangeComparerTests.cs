using Artas.Perception;
using SkiaSharp;
using Xunit;

namespace Artas.Core.Tests.Perception;

public sealed class PngVisualChangeComparerTests
{
    [Fact]
    public void IdenticalPngsHaveNoMeasuredPixelDifference()
    {
        var before = Png(4, 4);
        var after = Png(4, 4);

        var result = PngVisualChangeComparer.Compare(before, after);

        Assert.True(result.IsAvailable);
        Assert.True(result.DimensionsMatch);
        Assert.Equal(0, result.DifferentPixels);
        Assert.Equal(0, result.ChangedPixelRatio);
        Assert.False(result.HasObservedChange);
    }

    [Fact]
    public void OneChangedPixelIsCountedWithRatioAndMeanDelta()
    {
        var before = Png(4, 4);
        var after = Png(4, 4, (2, 1, SKColors.Black));

        var result = PngVisualChangeComparer.Compare(before, after);

        Assert.True(result.IsAvailable);
        Assert.Equal(1, result.DifferentPixels);
        Assert.Equal(1 / 16d, result.ChangedPixelRatio, 6);
        Assert.Equal(765d / (16 * 3), result.MeanAbsoluteChannelDelta, 6);
        Assert.True(result.HasObservedChange);
    }

    [Fact]
    public void DimensionMismatchIsObservedChangeButNotPixelCompared()
    {
        var result = PngVisualChangeComparer.Compare(Png(4, 4), Png(5, 4));

        Assert.True(result.IsAvailable);
        Assert.False(result.DimensionsMatch);
        Assert.True(result.HasObservedChange);
        Assert.Contains("dimensions changed", result.Diagnostic);
    }

    [Fact]
    public void InvalidPngIsUnavailableRatherThanThrown()
    {
        var result = PngVisualChangeComparer.Compare(new byte[] { 1, 2, 3 }, Png(2, 2));

        Assert.False(result.IsAvailable);
        Assert.False(result.HasObservedChange);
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
}
