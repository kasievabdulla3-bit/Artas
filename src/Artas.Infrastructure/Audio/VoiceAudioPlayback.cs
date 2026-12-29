using NAudio.Wave;

namespace Artas.Infrastructure.Audio;

internal static class VoiceAudioPlayback
{
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static async Task PlayWaveAsync(byte[] audio, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(audio, writable: false);
        using var reader = new WaveFileReader(stream);
        await PlayAsync(reader, cancellationToken).ConfigureAwait(false);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static async Task PlayMp3Async(byte[] audio, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Artas.Core.Paths.ArtasPaths.TemporaryDirectory, "artas-voice-" + Guid.NewGuid().ToString("N") + ".mp3");
        try
        {
            await File.WriteAllBytesAsync(path, audio, cancellationToken).ConfigureAwait(false);
            using var reader = new Mp3FileReader(path);
            await PlayAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task PlayAsync(IWaveProvider source, CancellationToken cancellationToken)
    {
        using var output = new WaveOut();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is not null) completion.TrySetException(args.Exception);
            else completion.TrySetResult();
        };
        output.Init(source);
        using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        output.Play();
        await completion.Task.ConfigureAwait(false);
    }
}
