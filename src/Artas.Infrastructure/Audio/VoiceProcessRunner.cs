using System.ComponentModel;
using System.Diagnostics;

namespace Artas.Infrastructure.Audio;

internal static class VoiceProcessRunner
{
    public static async Task<string> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, Action<string>? outputLine, CancellationToken cancellationToken, string? input = null)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false, true),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        PlatformSoundCuePlayer.ScrubSecretEnvironment(process.StartInfo);
        process.StartInfo.Environment["PYTHONUTF8"] = "1";
        process.StartInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        var lines = new List<string>();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            process.Start();
            var stdout = DrainAsync(process.StandardOutput, lines, outputLine, cancellationToken);
            var stderr = DrainAsync(process.StandardError, lines, outputLine, cancellationToken);
            if (input is not null) await process.StandardInput.WriteAsync(input).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).WaitAsync(timeoutSource.Token).ConfigureAwait(false);
            var tail = string.Join(" ", lines.TakeLast(8)).Trim();
            if (process.ExitCode != 0) throw new InvalidOperationException("Процесс voice runtime завершился с кодом " + process.ExitCode + (tail.Length == 0 ? "." : ": " + tail));
            return tail;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException("Voice runtime не завершил операцию за отведённое время.");
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException("Не удалось запустить voice runtime: " + error.Message, error);
        }
    }

    private static async Task DrainAsync(StreamReader reader, List<string> lines, Action<string>? outputLine, CancellationToken cancellationToken)
    {
        try
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                var clean = line.Trim();
                if (clean.Length == 0) continue;
                lock (lines) lines.Add(clean.Length > 500 ? clean[..500] : clean);
                outputLine?.Invoke(clean.Length > 180 ? clean[..180] : clean);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
    }
}
