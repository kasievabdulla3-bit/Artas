namespace Artas.Core.Hardware;

public sealed record GpuInfo(string Name, string Vendor, int? VramTotalMb, int? VramUsedMb, double? UtilizationPercent, string Backend);
