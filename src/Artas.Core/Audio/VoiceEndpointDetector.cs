namespace Artas.Core.Audio;

public sealed class VoiceEndpointDetector
{
    public const double MaxCaptureSeconds = 120.0;
    private const double AutoStopSilenceSeconds = 1.05;
    private const double EndpointMinDuration = 0.45;
    private const double SpeechFloor = 0.012;
    private const double SilenceFloor = 0.006;
    private const double NoiseStart = 0.004;
    private const double NoiseMin = 0.0015;
    private const double NoiseMax = 0.035;

    private double _noiseFloor = NoiseStart;
    private int _consecutiveSpeechFrames;
    private bool _speechDetected;
    private double? _silenceStartedSeconds;

    public bool SpeechDetected => _speechDetected;

    public bool Update(double rootMeanSquare, double elapsedSeconds, bool autoStopEnabled = true)
    {
        if (elapsedSeconds >= MaxCaptureSeconds)
        {
            return true;
        }

        var rms = Math.Max(0.0, rootMeanSquare);
        if (!_speechDetected)
        {
            var speechThreshold = Math.Max(SpeechFloor, _noiseFloor * 2.8);
            if (rms >= speechThreshold)
            {
                _consecutiveSpeechFrames++;
                if (_consecutiveSpeechFrames >= 2)
                {
                    _speechDetected = true;
                    _silenceStartedSeconds = null;
                }
            }
            else
            {
                _consecutiveSpeechFrames = 0;
                _noiseFloor = ClampNoiseFloor(_noiseFloor * 0.92 + rms * 0.08);
            }

            return false;
        }

        var silenceThreshold = Math.Max(SilenceFloor, _noiseFloor * 1.7);
        if (rms < silenceThreshold)
        {
            _noiseFloor = ClampNoiseFloor(_noiseFloor * 0.94 + rms * 0.06);
            _silenceStartedSeconds ??= elapsedSeconds;
            return autoStopEnabled
                && elapsedSeconds >= EndpointMinDuration
                && elapsedSeconds - _silenceStartedSeconds.Value >= AutoStopSilenceSeconds;
        }

        _silenceStartedSeconds = null;
        return false;
    }

    private static double ClampNoiseFloor(double value) => Math.Min(NoiseMax, Math.Max(NoiseMin, value));

}
