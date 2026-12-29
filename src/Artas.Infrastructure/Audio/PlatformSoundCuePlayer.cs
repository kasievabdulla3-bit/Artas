using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Artas.Core.Audio;
using Artas.Core.Configuration;

namespace Artas.Infrastructure.Audio;

public sealed class PlatformSoundCuePlayer : ISoundCuePlayer
{
    private const int SampleRate = 44100;
    private const string Version = "v1";
    private static readonly IReadOnlyDictionary<SoundCue, Note[]> Notes = new Dictionary<SoundCue, Note[]>
    {
        [SoundCue.Ready] =
        [
            new Note(659.25, 0.000, 0.16, 0.22, 0.060),
            new Note(987.77, 0.055, 0.24, 0.20, 0.090),
        ],
        [SoundCue.Attention] =
        [
            new Note(880.00, 0.000, 0.11, 0.15, 0.050),
            new Note(880.00, 0.145, 0.14, 0.13, 0.060),
        ],
        [SoundCue.Done] =
        [
            new Note(783.99, 0.000, 0.18, 0.14, 0.070),
            new Note(1174.66, 0.000, 0.18, 0.08, 0.060),
        ],
        [SoundCue.Error] =
        [
            new Note(523.25, 0.000, 0.14, 0.18, 0.060),
            new Note(415.30, 0.090, 0.20, 0.18, 0.080),
        ],
        [SoundCue.Cancelled] =
        [
            new Note(659.25, 0.000, 0.12, 0.12, 0.055),
            new Note(587.33, 0.070, 0.17, 0.10, 0.075),
        ],
    };

    private readonly string _directory;
    private readonly object _fileLock = new();

    public PlatformSoundCuePlayer(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Sound cue directory is required.", nameof(directory));
        }

        _directory = directory;
    }

    public Task WarmAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        foreach (var cue in Notes.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                EnsureFile(cue);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
        }
    }, cancellationToken);

    public void Play(SoundCue cue) => _ = Task.Run(() =>
    {
        try
        {
            var path = EnsureFile(cue);
            if (OperatingSystem.IsWindows())
            {
                PlayWindowsSound(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    });

    private string EnsureFile(SoundCue cue)
    {
        var path = Path.Combine(_directory, CueName(cue) + "-" + Version + ".wav");
        var expected = Synthesize(cue);
        if (File.Exists(path))
        {
            return path;
        }

        lock (_fileLock)
        {
            if (File.Exists(path))
            {
                return path;
            }

            Directory.CreateDirectory(_directory);
            var temporary = Path.Combine(_directory, "." + CueName(cue) + "-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, expected);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }

        return path;
    }

    private static string CueName(SoundCue cue) => cue switch
    {
        SoundCue.Ready => "ready",
        SoundCue.Attention => "attention",
        SoundCue.Done => "done",
        SoundCue.Error => "error",
        SoundCue.Cancelled => "cancelled",
        _ => throw new InvalidOperationException("Unknown sound cue."),
    };

    private static byte[] Synthesize(SoundCue cue)
    {
        if (!Notes.TryGetValue(cue, out var notes))
        {
            throw new InvalidOperationException("Unknown sound cue.");
        }

        var totalSeconds = notes.Max(note => note.Start + note.Duration) + 0.02;
        var sampleCount = (int)(totalSeconds * SampleRate);
        var samples = new double[sampleCount];
        foreach (var note in notes)
        {
            var offset = (int)(note.Start * SampleRate);
            var count = (int)(note.Duration * SampleRate);
            var attack = (int)(0.006 * SampleRate);
            for (var index = 0; index < count && offset + index < sampleCount; index++)
            {
                var time = index / (double)SampleRate;
                var envelope = (index < attack ? index / (double)attack : 1.0) * Math.Exp(-time / note.Tau);
                var phase = 2 * Math.PI * note.Frequency * time;
                var sample = Math.Sin(phase) + 0.16 * Math.Sin(2 * phase) + 0.05 * Math.Sin(3 * phase);
                samples[offset + index] += note.Gain * envelope * sample;
            }
        }

        var peak = Math.Max(1e-9, samples.Max(Math.Abs));
        var scale = Math.Min(1.0, 0.9 / peak);
        var pcm = new byte[sampleCount * 2];
        for (var index = 0; index < sampleCount; index++)
        {
            var value = (short)(samples[index] * scale * 32767);
            pcm[index * 2] = (byte)value;
            pcm[index * 2 + 1] = (byte)(value >> 8);
        }

        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + pcm.Length);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(SampleRate);
            writer.Write(SampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(pcm.Length);
            writer.Write(pcm);
        }

        return output.ToArray();
    }



    internal static void ScrubSecretEnvironment(ProcessStartInfo startInfo)
    {
        // Keep caches of pip, Hugging Face, PyTorch and voice workers in this installation.
        // Do not change the environment of user-launched applications or terminals.
        var temp = Artas.Core.Paths.ArtasPaths.TemporaryDirectory;
        var cache = Path.Combine(Artas.Core.Paths.ArtasPaths.DataDirectory, "cache");
        var env = startInfo.Environment;
        env["TEMP"] = env["TMP"] = env["TMPDIR"] = temp;
        env["XDG_CACHE_HOME"] = cache;
        env["PIP_CACHE_DIR"] = Path.Combine(cache, "pip");
        env["HF_HOME"] = Path.Combine(cache, "huggingface");
        env["HF_HUB_CACHE"] = env["HUGGINGFACE_HUB_CACHE"] = Path.Combine(cache, "huggingface", "hub");
        env["TRANSFORMERS_CACHE"] = Path.Combine(cache, "transformers");
        env["TORCH_HOME"] = Path.Combine(cache, "torch");
        env["NUMBA_CACHE_DIR"] = Path.Combine(cache, "numba");
        env["PYTHONDONTWRITEBYTECODE"] = "1";
        foreach (var key in startInfo.Environment.Keys.ToArray())
        {
            if (SecretKeyClassifier.IsSecretKeyName(key))
            {
                startInfo.Environment.Remove(key);
            }
        }
    }

    private static async Task ReapPlayerAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private static void PlayWindowsSound(string path)
    {
        if (!PlaySound(path, IntPtr.Zero, 0x00020000 | 0x0001 | 0x0002))
        {
            throw new InvalidOperationException("Windows sound playback was rejected.");
        }
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySound(string sound, IntPtr module, uint flags);

    private sealed record Note(double Frequency, double Start, double Duration, double Gain, double Tau);
}
