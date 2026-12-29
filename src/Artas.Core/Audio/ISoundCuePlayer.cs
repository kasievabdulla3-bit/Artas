namespace Artas.Core.Audio;

public interface ISoundCuePlayer
{
    Task WarmAsync(CancellationToken cancellationToken = default);

    void Play(SoundCue cue);
}
