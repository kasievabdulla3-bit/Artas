using System.Text.Json.Serialization;

namespace Artas.Core.Audio;

[JsonConverter(typeof(JsonStringEnumConverter<VoiceProviderKind>))]
public enum VoiceProviderKind
{
    System,
    Piper,
    Kokoro,
    Qwen3,
    ElevenLabs,
    FishAudio,
}
