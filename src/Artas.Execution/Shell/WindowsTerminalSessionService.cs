using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Execution.Contracts;
using Porta.Pty;

namespace Artas.Execution.Shell;

public sealed class WindowsTerminalSessionService : PtyTerminalSessionService
{
    public override bool IsAvailable(ShellKind shell, out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "Windows ConPTY terminal backend is available only on Windows.";
            return false;
        }

        if (shell is not ShellKind.PowerShell and not ShellKind.Cmd)
        {
            unavailableReason = "Windows ConPTY terminal supports PowerShell and cmd.exe.";
            return false;
        }

        if (WindowsShellResolver.ResolveExecutable(shell) is null)
        {
            unavailableReason = shell == ShellKind.PowerShell
                ? "Neither PowerShell 7+ nor Windows PowerShell was found in the expected system locations."
                : "cmd.exe was not found in the Windows System32 directory.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    protected override async Task<PtyTerminalLaunch> SpawnAsync(TrustedRoot root, TerminalSessionStartRequest request, CancellationToken cancellationToken)
    {
        var executable = WindowsShellResolver.ResolveExecutable(request.Shell) ?? throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Requested Windows terminal shell executable is unavailable.");
        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system32 = Path.Combine(systemRoot, "System32");
        var options = new PtyOptions
        {
            Name = "artas-trusted-terminal",
            Cols = request.Columns,
            Rows = request.Rows,
            Cwd = root.FullPath,
            App = executable,
            CommandLine = request.Shell == ShellKind.PowerShell ? ["-NoLogo", "-NoProfile"] : [],
            Environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SystemRoot"] = systemRoot,
                ["windir"] = systemRoot,
                ["PATH"] = string.Join(';', system32, systemRoot, Path.Combine(system32, "Wbem"), Path.Combine(system32, "WindowsPowerShell", "v1.0")),
                ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
                ["COMSPEC"] = Path.Combine(system32, "cmd.exe"),
                ["TEMP"] = Path.GetTempPath(),
                ["TMP"] = Path.GetTempPath(),
                ["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ["USERNAME"] = Environment.UserName,
            },
            InheritEnvironment = false,
        };
        var connection = await PtyProvider.SpawnAsync(options, cancellationToken).ConfigureAwait(false);
        return new PtyTerminalLaunch(connection, null);
    }

}
