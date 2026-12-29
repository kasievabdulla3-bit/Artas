using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Hardware;

namespace Artas.Execution.Hardware;

public static class HardwareCapabilityDetector
{
    private const int MaxProcessOutputChars = 128 * 1024;

    public static async Task<HardwareSnapshot> CaptureAsync(CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        var cpuFirst = ReadCpuTimes();
        double? cpuPercent = null;
        if (cpuFirst is not null)
        {
            await Task.Delay(80, cancellationToken).ConfigureAwait(false);
            var cpuSecond = ReadCpuTimes();
            if (cpuSecond is not null)
            {
                cpuPercent = CalculateCpuPercent(cpuFirst.Value, cpuSecond.Value);
            }
        }
        else
        {
            notes.Add("CPU utilization sampling is not implemented on this platform; pressure is treated as unknown rather than assumed low.");
        }

        var (ramTotal, ramAvailable) = ReadMemoryMegabytes();
        if (ramAvailable is null)
        {
            notes.Add("Available system memory could not be measured exactly on this platform.");
        }

        int? physicalCores = null;
        if (physicalCores is null)
        {
            notes.Add("Physical CPU core count is an estimate; logical cores are used conservatively for adaptation.");
        }

        var gpus = await DetectGpusAsync(notes, cancellationToken).ConfigureAwait(false);
        if (gpus.Count == 0)
        {
            notes.Add("No GPU acceleration evidence was detected; local inference must not assume GPU support.");
        }

        return new HardwareSnapshot(
            RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(),
            ReadCpuName(),
            physicalCores,
            Environment.ProcessorCount,
            ramTotal,
            ramAvailable,
            ramTotal > 0 && ramAvailable is not null ? 100.0 * (1.0 - ramAvailable.Value / (double)ramTotal) : null,
            cpuPercent,
            ReadDiskFreeMegabytes(),
            gpus,
            notes,
            DateTimeOffset.UtcNow);
    }

    private static async Task<IReadOnlyList<GpuInfo>> DetectGpusAsync(List<string> notes, CancellationToken cancellationToken)
    {
        var nvidia = await TryDetectAsync(() => DetectNvidiaGpusAsync(cancellationToken)).ConfigureAwait(false);
        if (nvidia.Count != 0)
        {
            return nvidia;
        }

        if (OperatingSystem.IsWindows())
        {
            var windows = await TryDetectAsync(() => DetectWindowsGpusAsync(cancellationToken)).ConfigureAwait(false);
            if (windows.Count != 0)
            {
                notes.Add(windows.Any(gpu => gpu.Backend == "windows-registry-dedicated") ? "Windows GPU capacity uses registry DedicatedVideoMemory where available; entries without registry evidence fall back to approximate/driver-capped CIM AdapterRAM." : "Windows GPU capacity comes from CIM AdapterRAM and may be approximate or driver-capped.");
            }

            return windows;
        }

        return [];
    }


    private static async Task<IReadOnlyList<GpuInfo>> TryDetectAsync(Func<Task<IReadOnlyList<GpuInfo>>> detect)
    {
        try
        {
            return await detect().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private static async Task<IReadOnlyList<GpuInfo>> DetectNvidiaGpusAsync(CancellationToken cancellationToken)
    {
        var executable = ResolveTrustedSystemExecutable("nvidia-smi");
        if (executable is null)
        {
            return [];
        }

        var result = await RunProcessAsync(executable, ["--query-gpu=name,utilization.gpu,memory.used,memory.total", "--format=csv,noheader,nounits"], TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            return [];
        }

        var gpus = new List<GpuInfo>();
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 4)
            {
                continue;
            }

            double? utilization = double.TryParse(parts[1], out var util) ? util : null;
            int? used = int.TryParse(parts[2], out var usedValue) ? usedValue : null;
            int? total = int.TryParse(parts[3], out var totalValue) ? totalValue : null;
            gpus.Add(new GpuInfo(parts[0], "nvidia", total, used, utilization, "nvidia-driver"));
        }

        return gpus;
    }

    private static async Task<IReadOnlyList<GpuInfo>> DetectWindowsGpusAsync(CancellationToken cancellationToken)
    {
        var executable = ResolveTrustedSystemExecutable("powershell") ?? ResolveTrustedSystemExecutable("pwsh");
        if (executable is null)
        {
            return [];
        }

        const string command = """$items=foreach ($gpu in Get-CimInstance Win32_VideoController) { $registry=Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue | ForEach-Object { Get-ItemProperty -Path $_.PSPath -ErrorAction SilentlyContinue } | Where-Object { $_.DriverDesc -eq $gpu.Name -or $_.'HardwareInformation.AdapterString' -eq $gpu.Name } | Select-Object -First 1; $dedicated=$null; if ($null -ne $registry) { $property=$registry.PSObject.Properties['HardwareInformation.qwMemorySize']; if ($null -ne $property -and $null -ne $property.Value) { try { if ($property.Value -is [byte[]] -and $property.Value.Length -eq 8) { $dedicated=[System.BitConverter]::ToUInt64($property.Value,0) } else { $dedicated=[uint64]$property.Value } } catch { $dedicated=$null } } }; [pscustomobject]@{Name=$gpu.Name;AdapterRAM=[uint64]$gpu.AdapterRAM;DedicatedVideoMemory=$dedicated} }; $items | ConvertTo-Json -Compress""";
        var result = await RunProcessAsync(executable, ["-NoProfile", "-NonInteractive", "-Command", command], TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return [];
        }

        return ParseWindowsGpuJson(result.StandardOutput);
    }

    public static IReadOnlyList<GpuInfo> ParseWindowsGpuJson(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            var items = node is JsonArray array ? array : new JsonArray(node?.DeepClone());
            var gpus = new List<GpuInfo>();
            foreach (var item in items.OfType<JsonObject>())
            {
                var name = item["Name"]?.GetValue<string>() ?? "GPU";
                var lower = name.ToLowerInvariant();
                var vendor = lower.Contains("nvidia", StringComparison.Ordinal) ? "nvidia"
                    : lower.Contains("amd", StringComparison.Ordinal) || lower.Contains("radeon", StringComparison.Ordinal) ? "amd"
                    : lower.Contains("intel", StringComparison.Ordinal) ? "intel"
                    : "unknown";
                var adapterBytes = ReadPositiveUInt64(item["AdapterRAM"]);
                var dedicatedBytes = ReadPositiveUInt64(item["DedicatedVideoMemory"]);
                var vramBytes = dedicatedBytes > 0 ? dedicatedBytes : adapterBytes;
                int? vram = vramBytes > 0 ? (int)Math.Min(int.MaxValue, vramBytes / 1024 / 1024) : null;
                gpus.Add(new GpuInfo(name, vendor, vram, null, null, dedicatedBytes > 0 ? "windows-registry-dedicated" : "windows-cim"));
            }

            return gpus;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static ulong ReadPositiveUInt64(JsonNode? node)
    {
        if (node?.GetValueKind() != JsonValueKind.Number)
        {
            return 0;
        }

        if (node.AsValue().TryGetValue<ulong>(out var unsigned))
        {
            return unsigned;
        }

        return node.AsValue().TryGetValue<long>(out var signed) && signed > 0 ? (ulong)signed : 0;
    }

    private static async Task<ProcessOutput> RunProcessAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executable,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.StartInfo.Environment.Clear();
        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        process.StartInfo.Environment["SystemRoot"] = systemRoot;
        process.StartInfo.Environment["PATH"] = Path.Combine(systemRoot, "System32");

        process.Start();
        var stdoutTask = BoundedStringAsync(process.StandardOutput, cancellationToken);
        var stderrTask = BoundedStringAsync(process.StandardError, cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            return new ProcessOutput(-1, string.Empty, "timeout");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new ProcessOutput(process.ExitCode, stdout, stderr);
    }

    private static async Task<string> BoundedStringAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];
        var output = new System.Text.StringBuilder();
        while (true)
        {
            var read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (output.Length < MaxProcessOutputChars)
            {
                output.Append(buffer, 0, Math.Min(read, MaxProcessOutputChars - output.Length));
            }
        }

        return output.ToString();
    }

    private static string? ResolveTrustedSystemExecutable(string executableName)
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (executableName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));
            }
            else if (executableName.Equals("pwsh", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"));
            }
            else if (executableName.Equals("nvidia-smi", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(Path.Combine(systemRoot, "System32", "nvidia-smi.exe"));
            }
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static (long Total, long? Available) ReadMemoryMegabytes()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref status) && status.TotalPhys != 0)
            {
                return ((long)(status.TotalPhys / 1024 / 1024), (long)(status.AvailPhys / 1024 / 1024));
            }

            return (0, null);
        }

        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return memory > 0 ? (memory / 1024 / 1024, null) : (0, null);
    }

    private static string ReadCpuName()
    {
        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? RuntimeInformation.OSArchitecture.ToString();
    }

    private static long ReadDiskFreeMegabytes()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "/";
            return new DriveInfo(root).AvailableFreeSpace / 1024 / 1024;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    private static (ulong Total, ulong Idle)? ReadCpuTimes()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return null;
        }

        var idleTicks = FileTimeTicks(idle);
        var totalTicks = FileTimeTicks(kernel) + FileTimeTicks(user);
        return totalTicks == 0 ? null : (totalTicks, idleTicks);
    }

    private static ulong FileTimeTicks(FileTime value) => ((ulong)value.HighDateTime << 32) | value.LowDateTime;

    private static double? CalculateCpuPercent((ulong Total, ulong Idle) first, (ulong Total, ulong Idle) second)
    {
        if (second.Total <= first.Total || second.Idle < first.Idle)
        {
            return null;
        }

        var totalDelta = second.Total - first.Total;
        var idleDelta = second.Idle - first.Idle;
        return totalDelta == 0 ? null : Math.Clamp(100.0 * (1.0 - idleDelta / (double)totalDelta), 0, 100);
    }


    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private sealed record ProcessOutput(int ExitCode, string StandardOutput, string StandardError);
}
