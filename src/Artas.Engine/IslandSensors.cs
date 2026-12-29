using System.Runtime.InteropServices;


namespace Artas.Engine;

internal readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

internal sealed class IslandSensors
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Size, Load;
        public ulong Physical, Available, Page, AvailablePage, Virtual, AvailableVirtual, Extended;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Memory data);
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, [Out] char[] name, int count);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect bounds, int size);

    private static bool Covers(Rect r, PixelRect screen) =>
        r.Left <= screen.X + 2 && r.Top <= screen.Y + 2 &&
        r.Right >= screen.Right - 2 && r.Bottom >= screen.Bottom - 2;

    public static bool Fullscreen(PixelRect screen)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == GetShellWindow() || !GetWindowRect(hwnd, out var r)) return false;
        var name = new char[128];
        var length = GetClassName(hwnd, name, name.Length);
        return length > 0 && new string(name, 0, length) is not ("WorkerW" or "Progman" or "Shell_TrayWnd")
            && (Covers(r, screen) || (DwmGetWindowAttribute(hwnd, 9, out var actual, Marshal.SizeOf<Rect>()) == 0 && Covers(actual, screen)));
    }

    private ulong lastIdle, lastTotal;
    private double next;
    public int? Cpu { get; private set; }
    public uint? Ram { get; private set; }
    public void Sample(double now)
    {
        if (now < next || !OperatingSystem.IsWindows()) return;
        next = now + 1.5;
        var memory = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
        if (GlobalMemoryStatusEx(ref memory)) Ram = memory.Load;
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return;
        var total = kernel + user;
        if (lastTotal != 0 && total > lastTotal && idle >= lastIdle)
            Cpu = Math.Clamp((int)Math.Round(100 - 100d * (idle - lastIdle) / (total - lastTotal)), 0, 100);
        lastIdle = idle;
        lastTotal = total;
    }
}
