namespace Artas.Core.Audio;

public sealed class VoiceInputLevelEventArgs(double rootMeanSquare, double normalizedLevel) : EventArgs
{
    public double RootMeanSquare { get; } = rootMeanSquare;

    public double NormalizedLevel { get; } = normalizedLevel;
}
