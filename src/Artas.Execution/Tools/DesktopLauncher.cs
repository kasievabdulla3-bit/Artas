using System.Diagnostics;

namespace Artas.Execution.Tools;

public sealed class DesktopLauncher : Artas.Core.Tools.IDesktopLauncher
{
    public bool CanOpenUrls => OperatingSystem.IsWindows();

    public bool CanOpenPaths => CanOpenUrls;

    public string? ResolveApplication(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 240 || name.Any(char.IsControl) || name.Contains('/') || name.Contains('\\'))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return ResolveWindowsApplication(name);
        }

        return FindOnPath(name, requireExecutable: true);
    }

    public void OpenUrl(Uri uri)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("Opening URLs is supported by the Windows desktop backend only.");
        }

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
    }

    public void OpenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.Any(char.IsControl))
        {
            throw new InvalidOperationException("Only absolute local paths without control characters can be opened.");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("Opening local paths is supported by the Windows desktop backend only.");
        }

        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }

    public void LaunchApplication(string executablePath) => LaunchApplication(executablePath, [], null);

    public void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory) =>
        LaunchApplication(executablePath, arguments, workingDirectory, verifyImmediateExit: true);

    public static void LaunchApplication(string executablePath, IReadOnlyList<string> arguments, string? workingDirectory, bool verifyImmediateExit)
    {
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Any(char.IsControl) || arguments.Count > 32 || arguments.Any(argument => argument.Length > 500 || argument.Any(char.IsControl)))
        {
            throw new InvalidOperationException("Application launch executable/arguments violate bounded safety requirements.");
        }

        var isWindowsShortcut = OperatingSystem.IsWindows() && executablePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
        if (isWindowsShortcut && arguments.Count != 0)
        {
            throw new InvalidOperationException("Windows shortcut launch cannot transparently forward arguments.");
        }

        var startInfo = new ProcessStartInfo(executablePath) { UseShellExecute = isWindowsShortcut };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            if (!Path.IsPathFullyQualified(workingDirectory) || !Directory.Exists(workingDirectory) || (File.GetAttributes(workingDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Application working directory is missing or unsafe.");
            }

            startInfo.WorkingDirectory = workingDirectory;
        }

        var process = Process.Start(startInfo);
        if (process is null)
        {
            return;
        }

        using (process)
        {
            if (verifyImmediateExit && process.WaitForExit(700) && process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Application exited immediately with code {process.ExitCode}.");
            }
        }
    }


    private static string? ResolveWindowsApplication(string name)
    {
        var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.COM")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(extension => extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || extension.Equals(".com", StringComparison.OrdinalIgnoreCase))
            .DefaultIfEmpty(".exe")
            .ToArray();
        var names = Path.HasExtension(name) ? [name] : extensions.Select(extension => name + extension.ToLowerInvariant()).Concat(extensions.Select(extension => name + extension.ToUpperInvariant())).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var candidateName in names)
        {
            var found = FindOnPath(candidateName, requireExecutable: false);
            if (found is not null)
            {
                return found;
            }
        }

        var normalizedName = new string(name.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        var systemFile = normalizedName switch
        {
            "notepad" => "notepad.exe",
            "mspaint" => "mspaint.exe",
            "calc" or "calculator" or "калькулятор" => "calc.exe",
            "taskmanager" or "taskmgr" => "taskmgr.exe",
            "explorer" => "explorer.exe",
            "snippingtool" => "SnippingTool.exe",
            "cmd" or "команднаястрока" or "команднуюстроку" => "cmd.exe",
            "powershell" or "повершелл" => Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"),
            "control" or "панельуправления" => "control.exe",
            "regedit" or "реестр" => "regedit.exe",
            "msconfig" or "конфигурациясистемы" => "msconfig.exe",
            _ => null,
        };
        if (systemFile is not null)
        {
            var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var directory in new[] { Path.Combine(windowsDirectory, "System32"), windowsDirectory })
            {
                var candidate = Path.Combine(directory, systemFile);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        var programFiles = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        }.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var wellKnown = normalizedName switch
        {
            "chrome" or "googlechrome" => new[] { @"Google\Chrome\Application\chrome.exe" },
            "msedge" or "edge" or "microsoftedge" => new[] { @"Microsoft\Edge\Application\msedge.exe" },
            "firefox" => new[] { @"Mozilla Firefox\firefox.exe" },
            "opera" or "operabrowser" => new[] { @"Opera\opera.exe" },
            "yandex" or "yandexbrowser" => new[] { @"Yandex\YandexBrowser\Application\browser.exe" },
            "brave" or "bravebrowser" => new[] { @"BraveSoftware\Brave-Browser\Application\brave.exe" },
            _ => [],
        };
        foreach (var root in programFiles)
        {
            foreach (var relative in wellKnown)
            {
                var candidate = Path.Combine(root, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static string? FindOnPath(string name, bool requireExecutable = false)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathRooted(directory))
            {
                continue;
            }

            var candidate = Path.Combine(directory, name);
            if (!File.Exists(candidate))
            {
                continue;
            }

            return candidate;
        }

        return null;
    }
}
