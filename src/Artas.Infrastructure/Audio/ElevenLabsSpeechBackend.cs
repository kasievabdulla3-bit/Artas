using System.Net.Http.Json;
using Artas.Core.Audio;
using Artas.Core.Security;

namespace Artas.Infrastructure.Audio;

public sealed class ElevenLabsSpeechBackend(HttpClient httpClient, ISecureCredentialStore credentials, string voiceId) : ISpeechSynthesisBackend
{
    internal const string KeyName = "artas.elevenlabs.api-key";
    public string Name => "elevenlabs-cloud";

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = Name + " playback is currently implemented for Windows.";
            return false;
        }

        if (voiceId.Length == 0)
        {
            unavailableReason = "Не выбран голос ElevenLabs.";
            return false;
        }

        var key = credentials.Read(KeyName);
        if (key.Status != ISecureCredentialStore.ReadStatus.Found || string.IsNullOrWhiteSpace(key.Value))
        {
            unavailableReason = "API key ElevenLabs не сохранён.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken)
    {
        if (!IsAvailable(out var unavailableReason)) return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, unavailableReason ?? "ElevenLabs unavailable", Name);
        try
        {
            var key = credentials.Read(KeyName).Value!;
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.elevenlabs.io/v1/text-to-speech/" + Uri.EscapeDataString(voiceId) + "?output_format=mp3_44100_128");
            request.Headers.Add("xi-api-key", key);
            var speed = Math.Clamp(1.0 + Math.Clamp(rate, -10, 10) * 0.025, 0.7, 1.25);
            request.Content = JsonContent.Create(new { text, model_id = "eleven_multilingual_v2", voice_settings = new { stability = 0.48, similarity_boost = 0.78, style = 0.32, use_speaker_boost = true, speed } });
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var audio = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, "ElevenLabs synthesis failed: HTTP " + (int)response.StatusCode, Name);
            if (audio.Length < 1000) return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, "ElevenLabs returned unexpectedly small audio output.", Name);
            cancellationToken.ThrowIfCancellationRequested();
            await VoiceAudioPlayback.PlayMp3Async(audio, cancellationToken).ConfigureAwait(false);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "Speech was synthesized by ElevenLabs cloud and completed by Windows audio playback.", Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech synthesis was cancelled.", Name);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException or NAudio.MmException)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, error.Message, Name);
        }
    }
}
