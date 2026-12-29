namespace Artas.Core.Audio;

public sealed record VolumeSnapshot(int Percent, bool Muted, string Backend);
