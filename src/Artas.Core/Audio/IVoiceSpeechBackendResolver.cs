namespace Artas.Core.Audio;

public interface IVoiceSpeechBackendResolver
{
    ISpeechSynthesisBackend? Resolve();
}
