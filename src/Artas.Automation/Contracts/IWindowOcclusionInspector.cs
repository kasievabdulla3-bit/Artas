namespace Artas.Automation.Contracts;

public interface IWindowOcclusionInspector
{
    Task<WindowOcclusionResult> InspectSegmentAsync(WindowInfo targetWindow, int startX, int startY, int endX, int endY, CancellationToken cancellationToken);
}
