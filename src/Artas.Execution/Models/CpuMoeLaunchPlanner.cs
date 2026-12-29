using Artas.Core.Models;

namespace Artas.Execution.Models;

internal static class CpuMoeLaunchPlanner
{
    public static (int GpuLayers, bool UseCpuMoe) Plan(PinnedModelArtifact? artifact, GgufMetadata metadata, int requestedGpuLayers, int contextSize, long totalVramMb)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (artifact is not { IsMoe: true, MoeGpuWeightRatio: > 0 } || requestedGpuLayers == 0 || totalVramMb <= 0)
        {
            return (requestedGpuLayers, false);
        }

        var modelSizeMb = artifact.SizeBytes / 1024.0 / 1024.0;
        if (modelSizeMb <= totalVramMb * 0.72)
        {
            return (requestedGpuLayers, false);
        }

        if (metadata.BlockCount is not > 0)
        {
            return (requestedGpuLayers, true);
        }

        var gpuResidentWeightMb = modelSizeMb * Math.Clamp(artifact.MoeGpuWeightRatio, 0.05, 0.6);
        var requestedLayers = requestedGpuLayers is -1 or 99 ? metadata.BlockCount.Value : requestedGpuLayers;
        var estimatedLayers = GpuLayerEstimator.Estimate(totalVramMb, gpuResidentWeightMb, metadata.BlockCount.Value, requestedLayers, contextSize);
        return (estimatedLayers, estimatedLayers > 0);
    }
}
