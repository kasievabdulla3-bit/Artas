using Artas.Execution.Contracts;

namespace Artas.Execution.Shell;

internal static class WindowsShellResolver
{
    public static string? ResolveExecutable(ShellKind shell)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (shell == ShellKind.Cmd)
        {
            var cmd = Path.Combine(systemRoot, "System32", "cmd.exe");
            return File.Exists(cmd) ? cmd : null;
        }

        if (shell != ShellKind.PowerShell)
        {
            return null;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        for (var version = 10; version >= 7; version--)
        {
            var candidate = Path.Combine(programFiles, "PowerShell", version.ToString(System.Globalization.CultureInfo.InvariantCulture), "pwsh.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var windowsPowerShell = Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(windowsPowerShell) ? windowsPowerShell : null;
    }
}
