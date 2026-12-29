namespace Artas.Automation.Contracts;

public interface IWindowStackingOrderProvider
{
    Task<IReadOnlyList<string>> ListWindowIdsInStackingOrderAsync(CancellationToken cancellationToken);
}
