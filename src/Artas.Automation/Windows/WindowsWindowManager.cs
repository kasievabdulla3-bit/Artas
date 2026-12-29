using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Artas.Automation.Contracts;

namespace Artas.Automation.Windows;

public sealed class WindowsWindowManager : IWindowController, IWindowStackingOrderProvider, ICoordinateSpaceProvider
{
    private const int GwlpExStyle = -20;
    private const long WsExToolWindow = 0x00000080L;
    private const uint SwmClose = 0x0010;
    private const int SwRestore = 9;
    private const int SwMinimize = 6;
    private const int SwMaximize = 3;
    private const int SwShowNormal = 1;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SpiGetWorkArea = 0x0030;
    private const int MonitorInfoPrimary = 1;

    public Task<IReadOnlyList<WindowInfo>> ListWindowsAsync(CancellationToken cancellationToken)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        var active = GetForegroundWindow();
        var windows = new List<WindowInfo>();
        var processNames = new Dictionary<uint, string?>();
        _ = EnumWindows((hwnd, _) =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (!IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) <= 0)
            {
                return true;
            }

            var extendedStyle = GetWindowLongPtr(hwnd, GwlpExStyle).ToInt64();
            if ((extendedStyle & WsExToolWindow) != 0)
            {
                return true;
            }

            var capacity = GetWindowTextLength(hwnd) + 1;
            var title = new StringBuilder(capacity);
            _ = GetWindowText(hwnd, title, capacity);
            if (title.Length == 0)
            {
                return true;
            }

            if (GetWindowThreadProcessId(hwnd, out var processId) == 0)
            {
                return true;
            }

            windows.Add(new WindowInfo(WindowId(hwnd), 0, Environment.MachineName, title.ToString(), hwnd == active, (int)processId, ProcessName(processId)));
            return windows.Count < 1000;
        }, IntPtr.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<WindowInfo>>(windows);

        string? ProcessName(uint processId)
        {
            if (processNames.TryGetValue(processId, out var cached))
            {
                return cached;
            }

            string? name = null;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)processId);
                name = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            processNames[processId] = name;
            return name;
        }
    }

    public async Task<IReadOnlyList<string>> ListWindowIdsInStackingOrderAsync(CancellationToken cancellationToken) =>
        (await ListWindowsAsync(cancellationToken).ConfigureAwait(false)).Select(window => window.Id).Reverse().ToArray();

    public async Task<bool> ActivateWindowAsync(string windowId, CancellationToken cancellationToken)
    {
        var hwnd = RequireWindow(windowId);
        _ = ShowWindowAsync(hwnd, SwRestore);
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0u : GetWindowThreadProcessId(foreground, out _);
        var currentThread = GetCurrentThreadId();
        var attached = foregroundThread != 0 && foregroundThread != currentThread && AttachThreadInput(currentThread, foregroundThread, true);
        bool activated;
        try
        {
            _ = BringWindowToTop(hwnd);
            activated = SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                _ = AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        return activated && GetForegroundWindow() == hwnd;
    }

    public async Task<bool> CloseWindowAsync(string windowId, CancellationToken cancellationToken)
    {
        var hwnd = RequireWindow(windowId);
        if (!PostMessage(hwnd, SwmClose, UIntPtr.Zero, IntPtr.Zero))
        {
            return false;
        }

        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        return !IsWindow(hwnd) || (await ListWindowsAsync(cancellationToken).ConfigureAwait(false)).All(window => window.Id != windowId);
    }

    public async Task<bool> MinimizeWindowAsync(string windowId, CancellationToken cancellationToken) =>
        await ShowAndVerifyAsync(windowId, SwMinimize, hwnd => IsIconic(hwnd), cancellationToken).ConfigureAwait(false);

    public async Task<bool> MaximizeWindowAsync(string windowId, CancellationToken cancellationToken) =>
        await ShowAndVerifyAsync(windowId, SwMaximize, hwnd => IsZoomed(hwnd), cancellationToken).ConfigureAwait(false);

    public async Task<bool> RestoreWindowAsync(string windowId, CancellationToken cancellationToken) =>
        await ShowAndVerifyAsync(windowId, SwShowNormal, hwnd => !IsZoomed(hwnd) && !IsIconic(hwnd), cancellationToken).ConfigureAwait(false);

    public async Task<bool> MoveResizeWindowAsync(string windowId, int x, int y, int width, int height, CancellationToken cancellationToken)
    {
        var hwnd = RequireWindow(windowId);
        if (IsZoomed(hwnd))
        {
            _ = ShowWindowAsync(hwnd, SwRestore);
            Thread.Sleep(80);
        }

        if (!SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate))
        {
            return false;
        }

        await Task.Delay(80, cancellationToken).ConfigureAwait(false);
        return GetWindowRect(hwnd, out var rect) && Math.Abs(rect.Left - x) <= 8 && Math.Abs(rect.Top - y) <= 8 && Math.Abs(rect.Width - width) <= 8 && Math.Abs(rect.Height - height) <= 8;
    }

    public Task<WindowGeometry?> GetWindowGeometryAsync(string windowId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hwnd = ParseWindowId(windowId);
        if (!IsWindow(hwnd) || !GetWindowRect(hwnd, out var rect))
        {
            return Task.FromResult<WindowGeometry?>(null);
        }

        return Task.FromResult<WindowGeometry?>(new WindowGeometry(rect.Left, rect.Top, rect.Width, rect.Height));
    }

    public Task<WindowWorkArea> GetPrimaryWorkAreaAsync(CancellationToken cancellationToken)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        if (!SystemParametersInfo(SpiGetWorkArea, 0, out var rect, 0))
        {
            throw new InvalidOperationException("Windows primary work area could not be read.");
        }

        return Task.FromResult(new WindowWorkArea(rect.Left, rect.Top, rect.Width, rect.Height));
    }

    public Task<CoordinateSpace> GetCoordinateSpaceAsync(CancellationToken cancellationToken)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        var monitors = new List<DisplayMonitorGeometry>();
        _ = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                monitors.Add(new DisplayMonitorGeometry(info.Monitor.Left, info.Monitor.Top, info.Monitor.Width, info.Monitor.Height));
            }

            return true;
        }, IntPtr.Zero);

        if (monitors.Count == 0)
        {
            var width = GetSystemMetrics(0);
            var height = GetSystemMetrics(1);
            monitors.Add(new DisplayMonitorGeometry(0, 0, width, height));
        }

        return Task.FromResult(new CoordinateSpace(monitors, "windows-user32"));
    }

    private static async Task<bool> ShowAndVerifyAsync(string windowId, int command, Func<IntPtr, bool> verify, CancellationToken cancellationToken)
    {
        var hwnd = RequireWindow(windowId);
        _ = ShowWindowAsync(hwnd, command);
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        return IsWindow(hwnd) && verify(hwnd);
    }

    private static IntPtr RequireWindow(string windowId)
    {
        var hwnd = ParseWindowId(windowId);
        return IsWindow(hwnd) ? hwnd : throw new InvalidOperationException("Windows window no longer exists.");
    }

    private static IntPtr ParseWindowId(string windowId)
    {
        if (!long.TryParse(windowId, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            throw new InvalidOperationException("Windows window id is invalid.");
        }

        return new IntPtr(value);
    }

    private static string WindowId(IntPtr hwnd) => hwnd.ToInt64().ToString("x", CultureInfo.InvariantCulture);

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("Windows window automation requires Microsoft Windows.");
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool EnumMonitorsProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, EnumMonitorsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1838:Avoid StringBuilder P/Invoke parameters", Justification = "Win32 GetWindowText writes a bounded caller-owned Unicode buffer.")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attachThread, uint attachToThread, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, out NativeRect rect, uint winIni);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
