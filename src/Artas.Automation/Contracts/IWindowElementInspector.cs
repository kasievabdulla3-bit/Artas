namespace Artas.Automation.Contracts;

public interface IWindowElementInspector
{
    Task<WindowElementInspection> InspectWindowAsync(WindowInfo window, WindowGeometry? geometry, CancellationToken cancellationToken);
}
