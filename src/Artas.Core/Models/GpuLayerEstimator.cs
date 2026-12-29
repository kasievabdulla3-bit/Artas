namespace Artas.Core.Models;

public static class GpuLayerEstimator
{
    public static int Estimate(long totalVramMb, double modelSizeMb, int blockCount, int requestedLayers, int contextSize)
    {
        if (totalVramMb <= 0 || modelSizeMb <= 0 || blockCount <= 0 || requestedLayers <= 0)
        {
            return 0;
        }

        var budget = totalVramMb * 0.78;
        var kvReserve = Math.Min(2048.0, Math.Max(256.0, contextSize * 0.12));
        var fixedWeights = modelSizeMb * 0.12;
        var perLayer = modelSizeMb * 0.88 / blockCount;
        var available = budget - kvReserve - fixedWeights;
        if (available <= 0 || perLayer <= 0)
        {
            return 0;
        }

        return Math.Max(0, Math.Min(requestedLayers, Math.Min(blockCount, (int)(available / perLayer))));
    }
}
