using System.Text.Json.Nodes;
using Artas.Core.Audio;
using Artas.Core.Security;

namespace Artas.Infrastructure.Audio;

public sealed class VoiceSpeechBackendResolver(JsonObject settings, VoicePythonRuntime runtime, ISecureCredentialStore credentials, HttpClient httpClient) : IVoiceSpeechBackendResolver
{
    public ISpeechSynthesisBackend? Resolve()
    {
        var provider = settings["voice_provider"]?.GetValue<string>() ?? "system";
        var voiceId = settings["voice_id"]?.GetValue<string>() ?? string.Empty;
        var artifact = settings["voice_artifact"]?.GetValue<string>() ?? string.Empty;
        var speaker = settings["voice_speaker"]?.GetValue<string>() ?? string.Empty;
        return provider switch
        {
            "kokoro" when artifact.Length != 0 && speaker.Length != 0 => new PythonVoiceSpeechBackend(runtime, "kokoro", artifact, speaker, "Kokoro local"),
            "qwen3" when artifact.Length != 0 && speaker.Length != 0 => new PythonVoiceSpeechBackend(runtime, "qwen", artifact, speaker, "Qwen3-TTS local"),
            "elevenlabs" => new ElevenLabsSpeechBackend(httpClient, credentials, voiceId),
            "fishaudio" => new FishAudioSpeechBackend(httpClient, credentials, voiceId, settings["fish_free"]?.GetValue<bool>() is not false),
            "system" when settings["voice_provider"] is not null => new WindowsPowerShellSpeechBackend(),
            _ => null,
        };
    }
}
