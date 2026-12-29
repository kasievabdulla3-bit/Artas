namespace Artas.Core.Audio;

public interface IMicrophoneCaptureSession : IDisposable
{
    event EventHandler<VoiceInputLevelEventArgs>? LevelChanged;

    TimeSpan Duration { get; }

    Task<CapturedAudio> StopAsync(CancellationToken cancellationToken);

    void Cancel();
}
