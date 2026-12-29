namespace Artas.Core.Audio;

public interface IVolumeController
{
    bool IsAvailable(out string? unavailableReason);

    Task<VolumeSnapshot> GetVolumeAsync(CancellationToken cancellationToken);

    Task<VolumeSnapshot> SetVolumeAsync(int percent, CancellationToken cancellationToken);

    Task<VolumeSnapshot> UnmuteAsync(CancellationToken cancellationToken);
}
