using System.ComponentModel;
using System.Diagnostics;

namespace Artas.Infrastructure.Audio;

internal static class SpeechProcessRunner
{
    private static readonly TimeSpan SpeechTimeout = TimeSpan.FromSeconds(90);

    internal static async Task RunAsync(string executable, IReadOnlyList<string> arguments, string? standardInput, CancellationToken cancellationToken)
    {
        await RunProcessAsync(
            executable,
            arguments,
            process => WriteTextInputAsync(process, standardInput),
            static process => DrainAsync(process.StandardOutput),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task RunBinaryInputAsync(string executable, IReadOnlyList<string> arguments, byte[] standardInput, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(standardInput);
        await RunProcessAsync(
            executable,
            arguments,
            process => WriteBinaryInputAsync(process, standardInput),
            static process => DrainAsync(process.StandardOutput),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<byte[]> RunForBinaryOutputAsync(string executable, IReadOnlyList<string> arguments, string? standardInput, int maxOutputBytes, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOutputBytes);

        byte[]? captured = null;
        await RunProcessAsync(
            executable,
            arguments,
            process => WriteTextInputAsync(process, standardInput),
            async process =>
            {
                captured = await ReadBinaryLimitedAsync(process.StandardOutput.BaseStream, maxOutputBytes).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return captured ?? [];
    }

    private static async Task RunProcessAsync(
        string executable,
        IReadOnlyList<string> arguments,
        Func<Process, Task> writeInput,
        Func<Process, Task> drainStandardOutput,
        CancellationToken cancellationToken)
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
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        PlatformSoundCuePlayer.ScrubSecretEnvironment(process.StartInfo);
        process.StartInfo.Environment["PYTHONUTF8"] = "1";
        process.StartInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SpeechTimeout);
        try
        {
            process.Start();
            var stdoutDrain = drainStandardOutput(process);
            var stderrDrain = DrainAsync(process.StandardError);
            await writeInput(process).ConfigureAwait(false);

            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await Task.WhenAll(stdoutDrain, stderrDrain).WaitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Speech backend exited with code {process.ExitCode}.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw new TimeoutException("Speech backend timed out before completing the bounded speech request.");
        }
        catch (IOException error)
        {
            TryKill(process);
            throw new InvalidOperationException("Speech backend closed its input or output unexpectedly.", error);
        }
        catch (Win32Exception error)
        {
            throw new InvalidOperationException("Speech backend executable could not be started.", error);
        }
    }

    private static async Task WriteTextInputAsync(Process process, string? standardInput)
    {
        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(standardInput).ConfigureAwait(false);
        }

        process.StandardInput.Close();
    }

    private static async Task WriteBinaryInputAsync(Process process, byte[] standardInput)
    {
        await process.StandardInput.BaseStream.WriteAsync(standardInput).ConfigureAwait(false);
        await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
        process.StandardInput.Close();
    }

    private static async Task<byte[]> ReadBinaryLimitedAsync(Stream stream, int maxOutputBytes)
    {
        var result = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var total = 0L;
        var overflow = false;
        while (true)
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total <= maxOutputBytes)
            {
                result.Write(buffer, 0, read);
            }
            else
            {
                overflow = true;
                var allowed = (int)Math.Max(0, maxOutputBytes - (total - read));
                if (allowed != 0)
                {
                    result.Write(buffer, 0, allowed);
                }
            }
        }

        if (overflow)
        {
            throw new InvalidOperationException("Speech backend produced more audio data than the bounded memory limit.");
        }

        return result.ToArray();
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        try
        {
            var buffer = new char[1024];
            while (await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false) != 0)
            {
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }
}
