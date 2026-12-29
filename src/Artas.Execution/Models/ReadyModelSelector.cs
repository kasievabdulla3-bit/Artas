using Artas.Core.Hardware;

namespace Artas.Execution.Models;

internal static class ReadyModelSelector
{
    public static (string Path, PinnedModelArtifact Artifact)? Select(IReadOnlyList<(PinnedModelArtifact Artifact, string Path)> readyModels, HardwareSnapshot? hardware)
    {
        ArgumentNullException.ThrowIfNull(readyModels);
        if (readyModels.Count == 0)
        {
            return null;
        }

        var automatic = readyModels.Where(item => item.Artifact.AutomaticSelection).ToArray();
        if (hardware is null)
        {
            if (automatic.Length != 0)
            {
                var best = automatic.OrderByDescending(item => HardwareAdjustedRank(item.Artifact, null)).First();
                return (best.Path, best.Artifact);
            }

            return (readyModels[0].Path, readyModels[0].Artifact);
        }

        var fitting = automatic.Where(item => PinnedModelCatalog.FitsArtifact(item.Artifact, hardware)).ToArray();
        if (fitting.Length != 0)
        {
            var bestFitting = fitting.OrderByDescending(item => HardwareAdjustedRank(item.Artifact, hardware)).First();
            return (bestFitting.Path, bestFitting.Artifact);
        }

        if (automatic.Length != 0)
        {
            var lightest = automatic.OrderBy(item => (item.Artifact.SizeBytes, item.Artifact.Level, item.Artifact.ParamsB)).First();
            return (lightest.Path, lightest.Artifact);
        }

        var explicitOnly = readyModels.OrderBy(item => (item.Artifact.SizeBytes, item.Artifact.Level, item.Artifact.ParamsB)).First();
        return (explicitOnly.Path, explicitOnly.Artifact);
    }

    private static (int Level, double ParamsB, long SizeBytes) HardwareAdjustedRank(PinnedModelArtifact artifact, HardwareSnapshot? hardware)
    {
        var preferDenseNineB = hardware is not null && PinnedModelCatalog.PrefersDenseNineB(hardware);
        if (artifact.Id == PinnedModelCatalog.Qwen9B.Id && !preferDenseNineB)
        {
            // Keep dense 9B below 4B unless hardware evidence justifies its measured latency.
            return (PinnedModelCatalog.Qwen4B.Level, PinnedModelCatalog.Qwen4B.ParamsB - 0.5, artifact.SizeBytes);
        }

        return (artifact.Level, artifact.ParamsB, artifact.SizeBytes);
    }
}
