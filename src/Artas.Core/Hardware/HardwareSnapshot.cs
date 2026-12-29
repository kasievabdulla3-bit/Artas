namespace Artas.Core.Hardware;

public sealed record HardwareSnapshot(
    string Platform,
    string Machine,
    string CpuName,
    int? CpuCoresPhysical,
    int CpuCoresLogical,
    long RamTotalMb,
    long? RamAvailableMb,
    double? RamPercent,
    double? CpuPercent,
    long DiskFreeMb,
    IReadOnlyList<GpuInfo> Gpus,
    IReadOnlyList<string> DetectionNotes,
    DateTimeOffset CapturedAt)
{
    public bool HasGpu => Gpus.Count != 0;

    public int TotalVramMb => Gpus.Sum(gpu => gpu.VramTotalMb ?? 0);

    public bool MemoryPressure => RamPercent >= 82 || (RamAvailableMb is { } available && available < 1536);

    public bool CpuPressure => CpuPercent >= 85;

    public bool GpuPressure => Gpus.Any(gpu =>
        gpu.UtilizationPercent >= 85
        || (gpu.VramTotalMb is > 0 && gpu.VramUsedMb is { } used && used / (double)Math.Max(1, gpu.VramTotalMb.Value) >= .88));
}
