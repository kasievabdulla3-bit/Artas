namespace Artas.Automation.Contracts;

public interface IWindowManager
{
    Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken);
}
