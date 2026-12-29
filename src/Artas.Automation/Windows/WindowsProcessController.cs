using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Artas.Automation.Contracts;

namespace Artas.Automation.Windows;

public sealed class WindowsProcessController : IProcessController
{
    private static readonly TimeSpan ExitWaitTimeout = TimeSpan.FromSeconds(2);

    public bool IsProcessControlAvailable => OperatingSystem.IsWindows();

    public bool IsOwnedByCurrentUser(ProcessIdentity process) =>
        OperatingSystem.IsWindows() && process.OwnerUid >= 0 && process.OwnerUid == CurrentUserStableId();

    public Task<IReadOnlyList<ProcessIdentity>> ListProcessesAsync(CancellationToken cancellationToken)
    {
        if (!IsProcessControlAvailable)
        {
            throw new InvalidOperationException("Process control requires Microsoft Windows.");
        }

        var processes = new List<ProcessIdentity>();
        foreach (var process in Process.GetProcesses())
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (process)
            {
                var identity = TryIdentity(process);
                if (identity is not null)
                {
                    processes.Add(identity);
                }
            }
        }

        return Task.FromResult<IReadOnlyList<ProcessIdentity>>(processes.OrderBy(static process => process.Pid).ToArray());
    }

    public async Task<bool> TerminateAsync(ProcessIdentity process, CancellationToken cancellationToken)
    {
        if (!IsProcessControlAvailable)
        {
            throw new InvalidOperationException("Process control requires Microsoft Windows.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var current = TryOpen(process.Pid);
        if (current is null || current.HasExited)
        {
            return true;
        }

        var currentIdentity = TryIdentity(current);
        if (currentIdentity is null || currentIdentity.StartTimeTicks != process.StartTimeTicks || !string.Equals(currentIdentity.Name, process.Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The process identity changed before termination; termination was not sent.");
        }

        try
        {
            _ = current.CloseMainWindow();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }

        if (await WaitForExitAsync(current, ExitWaitTimeout, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            current.Refresh();
            if (!current.HasExited)
            {
                current.Kill(entireProcessTree: false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            throw new InvalidOperationException("Windows process termination failed: " + ex.Message, ex);
        }

        return await WaitForExitAsync(current, TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
            try
            {
                process.Refresh();
                if (process.HasExited)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return true;
            }
        }

        return false;
    }


    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int CurrentUserStableId()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        return sid is null ? -1 : StableUserId(sid);
    }

    private static int TryGetOwnerStableId(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            return -1;
        }

        var token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(process.Handle, TokenQuery, out token) || token == IntPtr.Zero)
            {
                return -1;
            }

            var length = 0u;
            _ = GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out length);
            if (length == 0 || length > 4096)
            {
                return -1;
            }

            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetTokenInformation(token, TokenUser, buffer, length, out _))
                {
                    return -1;
                }

                var sid = Marshal.ReadIntPtr(buffer);
                if (!ConvertSidToStringSid(sid, out var sidTextPointer) || sidTextPointer == IntPtr.Zero)
                {
                    return -1;
                }

                try
                {
                    var sidText = Marshal.PtrToStringUni(sidTextPointer);
                    return string.IsNullOrWhiteSpace(sidText) ? -1 : StableUserId(sidText);
                }
                finally
                {
                    _ = LocalFree(sidTextPointer);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or ArgumentException)
        {
            return -1;
        }
        finally
        {
            if (token != IntPtr.Zero)
            {
                _ = CloseHandle(token);
            }
        }
    }

    private static int StableUserId(string sid)
    {
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sid));
        return BitConverter.ToInt32(hash, 0) & int.MaxValue;
    }

    private static int TryGetParentProcessId(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        try
        {
            var info = new ProcessBasicInformation();
            var status = NtQueryInformationProcess(process.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
            var parent = (long)(ulong)info.InheritedFromUniqueProcessId;
            return status == 0 && parent is > 0 and <= int.MaxValue ? (int)parent : 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or ArgumentException or EntryPointNotFoundException or DllNotFoundException)
        {
            return 0;
        }
    }

    private const uint TokenQuery = 0x0008;
    private const int TokenUser = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public IntPtr AffinityMask;
        public IntPtr BasePriority;
        public UIntPtr UniqueProcessId;
        public UIntPtr InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr processHandle, int processInformationClass, ref ProcessBasicInformation processInformation, int processInformationLength, out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, uint tokenInformationLength, out uint returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr stringSid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);

    private static Process? TryOpen(int pid)
    {
        try
        {
            return Process.GetProcessById(pid);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static ProcessIdentity? TryIdentity(Process process)
    {
        try
        {
            var startTicks = 0L;
            try
            {
                startTicks = process.StartTime.ToUniversalTime().Ticks;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }

            return new ProcessIdentity(process.Id, startTicks, process.ProcessName, TryGetOwnerStableId(process), TryGetParentProcessId(process), process.HasExited ? "X" : "S");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
