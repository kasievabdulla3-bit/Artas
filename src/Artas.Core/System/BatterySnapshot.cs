namespace Artas.Core.SystemStatus;

public sealed record BatterySnapshot(int Percent, string Status, string Name);
