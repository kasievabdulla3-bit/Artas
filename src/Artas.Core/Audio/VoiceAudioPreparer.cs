namespace Artas.Core.Audio;

public static class VoiceAudioPreparer
{
    public static float[] Prepare(float[] samples, int sampleRate = 16000)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0)
        {
            return [];
        }

        var result = new float[samples.Length];
        double mean = 0;
        foreach (var sample in samples)
        {
            mean += sample;
        }

        mean /= samples.Length;
        var peak = 0f;
        for (var index = 0; index < samples.Length; index++)
        {
            var value = (float)(samples[index] - mean);
            result[index] = value;
            peak = Math.Max(peak, Math.Abs(value));
        }

        var scale = 1f;
        if (peak > 0.98f)
        {
            scale = 0.98f / peak;
        }
        else if (peak is >= 0.003f and < 0.2f && HasSpeechLikeActivity(result, sampleRate))
        {
            scale = Math.Min(2.5f, 0.45f / peak);
        }

        if (scale != 1f)
        {
            for (var index = 0; index < result.Length; index++)
            {
                result[index] = Math.Clamp(result[index] * scale, -1f, 1f);
            }
        }

        return result;
    }

    public static bool HasSpeechLikeActivity(float[] samples, int sampleRate = 16000)
    {
        var frameLength = Math.Max(1, sampleRate / 10);
        var frameCount = (samples.Length + frameLength - 1) / frameLength;
        if (frameCount < 2)
        {
            return false;
        }

        var mean = samples.Length == 0 ? 0.0 : samples.Average();
        var rmsValues = new double[frameCount];
        for (var frame = 0; frame < frameCount; frame++)
        {
            var start = frame * frameLength;
            var length = Math.Min(frameLength, samples.Length - start);
            var sumSquares = 0.0;
            for (var index = start; index < start + length; index++)
            {
                var centered = samples[index] - mean;
                sumSquares += centered * centered;
            }

            rmsValues[frame] = Math.Sqrt(sumSquares / length);
        }

        var sorted = rmsValues.Order().ToArray();
        var noiseFloor = sorted[Math.Max(0, (int)Math.Floor((sorted.Length - 1) * 0.2))];
        var peakFrame = sorted[^1];
        if (peakFrame < 0.0005)
        {
            return false;
        }

        var dynamicRatio = noiseFloor > 0 ? peakFrame / noiseFloor : double.PositiveInfinity;
        var activeThreshold = Math.Max(Math.Max(noiseFloor * 1.8, peakFrame * 0.15), 0.0005);
        var activeFrames = rmsValues.Count(value => value >= activeThreshold);
        return dynamicRatio >= 1.5
            && activeFrames >= 2
            && activeFrames >= Math.Ceiling(frameCount * 0.05);
    }
}
