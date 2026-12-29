using System.Diagnostics;
using System.Runtime.InteropServices;
using Artas.Core.SystemStatus;

namespace Artas.Execution.SystemStatus;

public sealed class SystemStatusProvider : ISystemStatusProvider
{
    public SystemInfoSnapshot GetSystemInfo()
    {
        var memory = GetMemoryBytes();
        return new SystemInfoSnapshot(
            RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(),
            Environment.MachineName,
            Environment.ProcessorCount,
            memory > 0 ? memory : null);
    }

    public BatterySnapshot? GetBatteryStatus() => GetWindowsBatteryStatus();

    public IReadOnlyList<ProcessSnapshot> GetTopProcessesByMemory(int limit)
    {
        var processes = new List<ProcessSnapshot>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    processes.Add(new ProcessSnapshot(process.Id, process.ProcessName, process.PrivateMemorySize64));
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }
        }

        return processes
            .OrderByDescending(process => process.MemoryBytes)
            .Take(Math.Clamp(limit, 1, 50))
            .ToArray();
    }

    private static BatterySnapshot? GetWindowsBatteryStatus()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemPowerStatus(out var status) || (status.BatteryFlag & 128) != 0 || status.BatteryLifePercent == 255)
        {
            return null;
        }

        var charging = status.ACLineStatus switch
        {
            1 => "Charging",
            0 => "Discharging",
            _ => "Unknown",
        };
        if ((status.BatteryFlag & 8) != 0)
        {
            charging = "Charging";
        }

        return new BatterySnapshot(Math.Clamp((int)status.BatteryLifePercent, 0, 100), charging, "Windows power status");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    private static long? GetMemoryBytes()
    {
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return memory > 0 ? memory : null;
    }
}
