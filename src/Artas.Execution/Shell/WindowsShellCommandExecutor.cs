using System.Diagnostics;
using System.Text;
using Artas.Execution.Contracts;

namespace Artas.Execution.Shell;

public sealed class WindowsShellCommandExecutor : ISandboxedShellExecutor
{
    private const int MaxOutputChars = 64 * 1024;

    public bool IsAvailable(ShellKind shell, out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = "Windows shell execution is available only on Windows.";
            return false;
        }

        if (shell is not ShellKind.PowerShell and not ShellKind.Cmd)
        {
            unavailableReason = "Windows shell execution supports PowerShell and cmd.exe.";
            return false;
        }

        if (WindowsShellResolver.ResolveExecutable(shell) is null)
        {
            unavailableReason = shell == ShellKind.PowerShell
                ? "PowerShell was not found in the expected Windows locations."
                : "cmd.exe was not found in the Windows System32 directory.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public string? ValidateProjectContainment(string trustedRootPath)
    {
        try
        {
            return Directory.Exists(trustedRootPath) && (File.GetAttributes(trustedRootPath) & FileAttributes.ReparsePoint) == 0
                ? null
                : "Trusted shell working directory is missing or crosses a link.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "Trusted shell working directory could not be validated.";
        }
    }

    public async Task<SandboxedShellResult> ExecuteAsync(ShellCommandRequest request, CancellationToken cancellationToken)
    {
        var executable = WindowsShellResolver.ResolveExecutable(request.Shell) ?? throw new InvalidOperationException("Requested Windows shell executable is unavailable.");
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = request.TrustedRootPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.Arguments = request.Shell == ShellKind.PowerShell
            ? "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(request.Command))
            : "/d /s /c " + request.Command;
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var stdout = new BoundedOutput();
        var stderr = new BoundedOutput();
        process.OutputDataReceived += (_, args) => stdout.Append(args.Data);
        process.ErrorDataReceived += (_, args) => stderr.Append(args.Data);
        if (!process.Start())
        {
            return new SandboxedShellResult(-1, string.Empty, "Windows shell process could not be started.", false);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var cancellationKill = cancellationToken.Register(() => KillTree(process));
        var exitTask = process.WaitForExitAsync(CancellationToken.None);
        var timeoutTask = Task.Delay(request.Timeout, CancellationToken.None);
        var completed = await Task.WhenAny(exitTask, timeoutTask).ConfigureAwait(false);
        var timedOut = completed != exitTask;
        if (timedOut)
        {
            KillTree(process);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await exitTask.ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }

        process.WaitForExit();
        return new SandboxedShellResult(timedOut ? -1 : process.ExitCode, stdout.Text, stderr.Text, timedOut);
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private sealed class BoundedOutput
    {
        private readonly StringBuilder _builder = new();
        private bool _truncated;

        public void Append(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (_builder)
            {
                var remaining = MaxOutputChars - _builder.Length;
                if (remaining > 0)
                {
                    var text = line + '\n';
                    _builder.Append(text.Length <= remaining ? text : text[..remaining]);
                }

                if (!_truncated && _builder.Length >= MaxOutputChars)
                {
                    _truncated = true;
                    _builder.Append("\n[output truncated]");
                }
            }
        }

        public string Text
        {
            get
            {
                lock (_builder)
                {
                    return _builder.ToString().TrimEnd();
                }
            }
        }
    }
}
