using Artas.Core.Hardware;

namespace Artas.Core.Models;

public static class LocalModelSelector
{
    public static LocalModelFit? Choose(IReadOnlyList<LocalModelInfo> models, HardwareSnapshot hardware)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(hardware);
        if (models.Count == 0)
        {
            return null;
        }

        var usableModels = models.Where(model => !model.Incomplete).ToArray();
        if (usableModels.Length == 0)
        {
            return null;
        }

        var candidates = usableModels.Where(model => model.ParamsB > 0).ToArray();
        if (candidates.Length == 0)
        {
            var first = usableModels[0];
            return new LocalModelFit(first, false, 0, Math.Max(0, first.SizeMb));
        }

        var viable = candidates.Where(model => RequirementMb(model) <= BudgetMb(model, hardware)).ToArray();
        var chosen = viable.Length != 0
            ? viable.MaxBy(model => (model.ParamsB, model.SizeMb))!
            : candidates.MinBy(model => (RequirementMb(model), model.ParamsB, model.SizeMb))!;
        return new LocalModelFit(chosen, viable.Length != 0, BudgetMb(chosen, hardware), RequirementMb(chosen));
    }

    public static long RequirementMb(LocalModelInfo model) => model.SizeMb > 0 ? model.SizeMb : (long)(model.ParamsB * 820);

    private static long BudgetMb(LocalModelInfo model, HardwareSnapshot hardware)
    {
        var available = hardware.RamAvailableMb ?? hardware.RamTotalMb;
        var hostBudget = (long)(Math.Max(0, available - 2500) * 0.82);
        var vramBudget = hardware.TotalVramMb > 0 && !hardware.GpuPressure && !hardware.MemoryPressure
            ? (long)(hardware.TotalVramMb * 0.72)
            : 0;
        if (model.Moe)
        {
            return available >= 4096 ? hostBudget + vramBudget : 0;
        }

        if (vramBudget > 0)
        {
            var hostReserve = 1536 + Math.Min(1024.0, RequirementMb(model) * 0.08);
            return available >= hostReserve ? vramBudget : 0;
        }

        return hostBudget;
    }
}
