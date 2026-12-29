namespace Artas.Core.SystemStatus;

public interface INetworkStatusProbe
{
    Task<NetworkStatusSnapshot> ProbeAsync(CancellationToken cancellationToken);
}
