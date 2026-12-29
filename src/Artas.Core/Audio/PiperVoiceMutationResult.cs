namespace Artas.Core.Audio;

public sealed record PiperVoiceMutationResult(bool Success, string Message, PiperVoiceProfile? Profile = null);
