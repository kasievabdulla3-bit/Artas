using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Artas.Core.Audio;
using Artas.Core.Security;

namespace Artas.Infrastructure.Audio;

public sealed class FishAudioSpeechBackend(HttpClient httpClient, ISecureCredentialStore credentials, string voiceId, bool free = false) : ISpeechSynthesisBackend
{
    internal const string KeyName = "artas.fishaudio.api-key";
    private const string ModelName = "s3-pro";
    public string Name => "fishaudio-cloud";

    public bool IsAvailable(out string? unavailableReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            unavailableReason = Name + " playback is currently implemented for Windows.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(voiceId))
        {
            unavailableReason = "Не выбран голос FishAudio.";
            return false;
        }

        var key = credentials.Read(KeyName);
        if (key.Status != ISecureCredentialStore.ReadStatus.Found || string.IsNullOrWhiteSpace(key.Value))
        {
            unavailableReason = "API key FishAudio не сохранён.";
            return false;
        }

        unavailableReason = null;
        return true;
    }

    public async Task<SpeechSynthesisResult> SpeakAsync(string text, int rate, CancellationToken cancellationToken)
    {
        if (!IsAvailable(out var unavailableReason) || !OperatingSystem.IsWindows()) return new SpeechSynthesisResult(SpeechSynthesisStatus.Unavailable, unavailableReason ?? "FishAudio unavailable", Name);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = credentials.Read(KeyName).Value;
            if (string.IsNullOrWhiteSpace(key)) return new(SpeechSynthesisStatus.Unavailable, "Сохраните API-ключ FishAudio.", Name);
            using var request = CreateTtsRequest(key, voiceId, text, rate, free);
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new SpeechSynthesisResult(SpeechSynthesisStatus.Failed, FailureReason(response), Name);
            var audio = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (audio.Length < 1000 || response.Content.Headers.ContentType?.MediaType == "application/json")
                return new(SpeechSynthesisStatus.Failed, "FishAudio не вернул аудио. Повторите озвучку.", Name);
            cancellationToken.ThrowIfCancellationRequested();
            await VoiceAudioPlayback.PlayMp3Async(audio, cancellationToken).ConfigureAwait(false);
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Spoken, "Speech was synthesized by FishAudio cloud and completed by Windows audio playback.", Name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SpeechSynthesisResult(SpeechSynthesisStatus.Cancelled, "Speech synthesis was cancelled.", Name);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            return new(SpeechSynthesisStatus.Failed, "FishAudio не отвечает. Проверьте подключение и повторите попытку.", Name);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException or FormatException or ArgumentException or NAudio.MmException)
        {
            return new(SpeechSynthesisStatus.Failed, "Не удалось воспроизвести аудио FishAudio. Проверьте устройство вывода.", Name);
        }
    }

    internal static HttpRequestMessage CreateTtsRequest(string apiKey, string voiceId, string text, int rate, bool free = false)
    {
        var speed = Math.Clamp(1.0 + Math.Clamp(rate, -10, 10) * 0.025, 0.7, 1.25);
        var request = new HttpRequestMessage(HttpMethod.Post, "https://api.fish.audio/v1/tts");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Add("model", free ? "s3-pro-free" : ModelName);
        request.Content = JsonContent.Create(new
        {
            text,
            reference_id = voiceId,
            format = "mp3",
            prosody = new { speed },
        });
        return request;
    }

    internal static string FailureReason(HttpResponseMessage response)
    {
        var code = response.Headers.TryGetValues("x-fish-error-code", out var codes) ? codes.FirstOrDefault() : null;
        return code switch
        {
            "api_key_spend_limit_exceeded" => "Fish Audio отклонил запрос из-за лимита расходов этого ключа. Проверьте лимит ключа в панели API.",
            "insufficient_balance" or "insufficient_credit" => "Fish Audio сообщает о нехватке средств на балансе API. Кредиты сайта учитываются отдельно.",
            "insufficient_scope" => "У ключа Fish Audio нет разрешения на это действие.",
            "concurrency_exceeded" => "Fish Audio уже озвучивает другой запрос. Дождитесь его завершения.",
            "model_not_found" => "Эта модель Fish Audio недоступна. Проверьте выбор модели в библиотеке голосов.",
            _ => FailureReason(response.StatusCode)
        };
    }

    internal static string FailureReason(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "API key FishAudio отклонён. Проверьте ключ в настройках голоса.",
        HttpStatusCode.PaymentRequired => "Fish Audio отклонил оплату (402). Проверьте баланс API и лимит ключа в библиотеке голосов. Кредиты сайта учитываются отдельно.",
        HttpStatusCode.Forbidden => "FishAudio запретил доступ. Проверьте разрешения ключа.",
        HttpStatusCode.TooManyRequests => "FishAudio временно ограничил частоту запросов. Попробуйте позже.",
        _ => $"Ошибка FishAudio (HTTP {(int)status}). Повторите попытку позже.",
    };
}
