using Artas.Automation.Contracts;
using Artas.Core.Security;

namespace Artas.Automation;

internal static class WindowOcclusionEvaluator
{
    public static WindowOcclusionResult Evaluate(
        WindowInfo targetWindow,
        IReadOnlyList<WindowInfo> windows,
        IReadOnlyDictionary<string, WindowGeometry> geometries,
        IReadOnlyList<string> stackingOrder,
        int startX,
        int startY,
        int endX,
        int endY)
    {
        var targetIndex = IndexOf(stackingOrder, targetWindow.Id);
        if (targetIndex < 0)
        {
            return WindowOcclusionResult.Unavailable("The target window is absent from the managed window stacking order.");
        }

        for (var index = targetIndex + 1; index < stackingOrder.Count; index++)
        {
            var id = stackingOrder[index];
            var upper = windows.FirstOrDefault(window => string.Equals(window.Id, id, StringComparison.Ordinal));
            if (upper is null)
            {
                return WindowOcclusionResult.Unavailable("The managed window stacking order changed while visibility was being verified.");
            }

            if (!DesktopCanOverlap(targetWindow.Desktop, upper.Desktop))
            {
                continue;
            }

            if (!geometries.TryGetValue(id, out var geometry))
            {
                return WindowOcclusionResult.Unavailable($"Geometry for overlapping managed window '{ExternalTextSanitizer.SanitizeSingleLine(upper.Title, 100)}' could not be verified.");
            }

            if (geometry.Width <= 0 || geometry.Height <= 0)
            {
                continue;
            }

            if (SegmentIntersectsRectangle(startX, startY, endX, endY, geometry))
            {
                var title = ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(upper.Title), 120);
                return WindowOcclusionResult.Occluded($"window '{title}' [{upper.Id}]");
            }
        }

        return WindowOcclusionResult.Visible;
    }

    internal static bool SegmentIntersectsRectangle(int startX, int startY, int endX, int endY, WindowGeometry rectangle)
    {
        if (rectangle.Width <= 0 || rectangle.Height <= 0)
        {
            return false;
        }

        var minimumX = (double)rectangle.X;
        var minimumY = (double)rectangle.Y;
        var maximumX = rectangle.X + (double)rectangle.Width;
        var maximumY = rectangle.Y + (double)rectangle.Height;
        var deltaX = (double)endX - startX;
        var deltaY = (double)endY - startY;
        var near = 0.0;
        var far = 1.0;

        if (!Clip(-deltaX, startX - minimumX, ref near, ref far)
            || !Clip(deltaX, maximumX - startX, ref near, ref far)
            || !Clip(-deltaY, startY - minimumY, ref near, ref far)
            || !Clip(deltaY, maximumY - startY, ref near, ref far))
        {
            return false;
        }

        return near <= far;
    }

    private static bool Clip(double denominator, double numerator, ref double near, ref double far)
    {
        if (denominator == 0)
        {
            return numerator >= 0;
        }

        var ratio = numerator / denominator;
        if (denominator < 0)
        {
            if (ratio > far)
            {
                return false;
            }

            if (ratio > near)
            {
                near = ratio;
            }
        }
        else
        {
            if (ratio < near)
            {
                return false;
            }

            if (ratio < far)
            {
                far = ratio;
            }
        }

        return true;
    }

    private static int IndexOf(IReadOnlyList<string> ids, string targetId)
    {
        for (var index = 0; index < ids.Count; index++)
        {
            if (string.Equals(ids[index], targetId, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool DesktopCanOverlap(int targetDesktop, int upperDesktop) =>
        upperDesktop == targetDesktop || upperDesktop == -1 || targetDesktop == -1;
}
