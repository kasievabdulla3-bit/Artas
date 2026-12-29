namespace Artas.Core.SystemStatus;

public interface ISystemStatusProvider
{
    SystemInfoSnapshot GetSystemInfo();

    BatterySnapshot? GetBatteryStatus();

    IReadOnlyList<ProcessSnapshot> GetTopProcessesByMemory(int limit);
}
