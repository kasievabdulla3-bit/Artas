namespace Artas.Automation.Contracts;

public interface IWindowController : IWindowManager
{
    Task<bool> ActivateWindowAsync(string windowId, CancellationToken cancellationToken);

    Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken);

    Task<bool> MinimizeWindowAsync(string windowId, CancellationToken cancellationToken);

    Task<bool> MaximizeWindowAsync(string windowId, CancellationToken cancellationToken);

    Task<bool> RestoreWindowAsync(string windowId, CancellationToken cancellationToken);

    Task<bool> MoveResizeWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken);

    Task<WindowGeometry?> GetWindowGeometryAsync(string windowId, CancellationToken cancellationToken);

    Task<WindowWorkArea> GetPrimaryWorkAreaAsync(CancellationToken cancellationToken);
}
