namespace Artas.Automation.Contracts;

public interface ICoordinateSpaceProvider
{
    Task<CoordinateSpace> GetCoordinateSpaceAsync(CancellationToken cancellationToken);
}
