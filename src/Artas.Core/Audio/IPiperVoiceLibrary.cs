namespace Artas.Core.Audio;

public interface IPiperVoiceLibrary
{
    Task<IReadOnlyList<PiperVoiceProfile>> ListAsync(CancellationToken cancellationToken);

    Task<PiperVoiceMutationResult> ImportAsync(string displayName, string modelPath, CancellationToken cancellationToken);

    Task<PiperVoiceMutationResult> RemoveAsync(string id, CancellationToken cancellationToken);
}
