namespace Artas.Core.Audio;

public sealed record CapturedAudio(float[] Samples, int SampleRate, bool Truncated, string? CaptureError = null)
{
    public TimeSpan Duration => SampleRate <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Samples.Length / (double)SampleRate);
}
