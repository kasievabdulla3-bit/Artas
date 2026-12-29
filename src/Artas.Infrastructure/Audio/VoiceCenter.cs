using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Audio;
using Artas.Core.Configuration;
using Artas.Core.Security;

namespace Artas.Infrastructure.Audio;

public sealed class VoiceCenter(HttpClient httpClient, IArtasConfigStore configStore, ISecureCredentialStore credentials, string dataDirectory, VoicePythonRuntime runtime, JsonObject? runtimeSettings = null) : IVoiceCenter, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _statePath = Path.Combine(dataDirectory, "voice_center.json");
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly object _installLock = new();
    private VoiceInstallProgress _install = new(false, string.Empty, string.Empty, 0, null, null);
    private Task? _installTask;

    private static readonly VoiceProviderDescriptor[] ProviderList =
    [
        new(VoiceProviderKind.System, "Системный", "Голос Windows", "Без установки моделей", true, false),
        new(VoiceProviderKind.Piper, "Piper", "Лёгкие модели", "Импорт с компьютера", true, false),
        new(VoiceProviderKind.Kokoro, "Kokoro", "Компактная модель", "Русские голоса на CPU", true, false),
        new(VoiceProviderKind.Qwen3, "Qwen3-TTS", "Выразительная речь", "Требует больше памяти", true, false),
        new(VoiceProviderKind.ElevenLabs, "ElevenLabs", "Эмоции и персонажи", "Нужен API-ключ", false, true),
        new(VoiceProviderKind.FishAudio, "FishAudio", "Миллионы голосов", "Нужен API-ключ", false, true),
    ];

    public async Task<VoiceCenterSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        var state = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        var install = CurrentInstall();
        var status = install.Running
            ? install.Stage + (install.Detail.Length == 0 ? string.Empty : " · " + install.Detail)
            : install.Error is { Length: > 0 } installError
                ? "Ошибка установки: " + installError
                : state.SelectedProvider switch
                {
                    VoiceProviderKind.ElevenLabs when !HasKey(VoiceProviderKind.ElevenLabs) => "Введите API key ElevenLabs, чтобы искать и подключать голоса.",
                    VoiceProviderKind.FishAudio when !HasKey(VoiceProviderKind.FishAudio) => "Введите API key FishAudio, чтобы искать и подключать голоса.",
                    VoiceProviderKind.System => "Используется системная озвучка Windows.",
                    VoiceProviderKind.Piper => "Piper использует локально импортированные voice models.",
                    _ when state.ActiveVoiceName.Length != 0 => "Активный голос: " + state.ActiveVoiceName,
                    _ => "Выберите и установите голос из каталога.",
                };
        return new VoiceCenterSnapshot(state.SelectedProvider, state.ActiveVoiceId, state.ActiveVoiceName, status, HasKey(VoiceProviderKind.ElevenLabs), HasKey(VoiceProviderKind.FishAudio), ProviderList, state.InstalledVoices, install, runtimeSettings?["fish_free"]?.GetValue<bool>() is not false);
    }

    public async Task<IReadOnlyList<VoiceCatalogItem>> SearchAsync(VoiceProviderKind provider, string query, CancellationToken cancellationToken)
    {
        query = (query ?? string.Empty).Trim();
        var state = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        IEnumerable<VoiceCatalogItem> curated = CuratedCatalog(provider).Select(item => item with { Installed = IsInstalled(state, item.Id, item.Provider) });
        if (query.Length != 0)
        {
            curated = curated.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Description.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Language.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var results = curated.Take(40).ToList();
        if (provider is VoiceProviderKind.Kokoro or VoiceProviderKind.Qwen3) results.AddRange(await SearchHuggingFaceAsync(provider, query, state, cancellationToken).ConfigureAwait(false));
        if (provider == VoiceProviderKind.ElevenLabs) results.AddRange(await SearchElevenLabsAsync(query, state, cancellationToken).ConfigureAwait(false));
        if (provider == VoiceProviderKind.FishAudio) results.AddRange(await SearchFishAudioAsync(query, state, cancellationToken).ConfigureAwait(false));
        return results.GroupBy(item => item.Id, StringComparer.Ordinal).Select(group => group.First()).Take(50).ToArray();
    }

    public async Task<VoiceOperationResult> SelectProviderAsync(VoiceProviderKind provider, CancellationToken cancellationToken)
    {
        if (provider is not (VoiceProviderKind.System or VoiceProviderKind.Piper))
            return new VoiceOperationResult(false, "Выберите голос в библиотеке провайдера.");
        await MutateAsync(state =>
        {
            state.SelectedProvider = provider;
            state.ActiveVoiceId = string.Empty;
            state.ActiveVoiceName = string.Empty;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        await SaveSelectionAsync(provider, string.Empty, string.Empty, null, null, cancellationToken).ConfigureAwait(false);
        return new VoiceOperationResult(true, "Провайдер озвучки изменён.");
    }

    public Task<VoiceOperationResult> InstallAsync(string voiceId, VoiceProviderKind provider, string? artifactId, string? speaker, string? publicOwnerId, string? name, CancellationToken cancellationToken)
    {
        voiceId = (voiceId ?? string.Empty).Trim();
        name = string.IsNullOrWhiteSpace(name) ? voiceId : name.Trim();
        if (voiceId.Length == 0) return Task.FromResult(new VoiceOperationResult(false, "Не выбран голос для установки."));
        if (provider == VoiceProviderKind.ElevenLabs) return InstallElevenLabsAsync(voiceId, publicOwnerId, name, cancellationToken);
        if (provider == VoiceProviderKind.FishAudio) return InstallFishAudioAsync(voiceId, name, cancellationToken);
        if (provider is not (VoiceProviderKind.Kokoro or VoiceProviderKind.Qwen3)) return Task.FromResult(new VoiceOperationResult(false, "Этот provider не использует downloadable voices."));
        if (provider == VoiceProviderKind.Kokoro && artifactId is not ("hexgrad/Kokoro-82M" or "zaakirio/kokoro-ru"))
            return Task.FromResult(new VoiceOperationResult(false, "Этот community artifact не является проверенным Kokoro voicepack. Artas не будет устанавливать его как голос, пока не сможет подтвердить layout и speaker."));
        if (provider == VoiceProviderKind.Qwen3 && speaker is null or "")
            return Task.FromResult(new VoiceOperationResult(false, "Для Qwen3-TTS не выбран speaker."));

        lock (_installLock)
        {
            if (_installTask is { IsCompleted: false }) return Task.FromResult(new VoiceOperationResult(false, "Другая voice-модель уже устанавливается."));
            SetInstall(new VoiceInstallProgress(true, "Подготовка установки", name, 2, voiceId, null));
            _installTask = Task.Run(async () =>
            {
                try
                {
                    var engine = provider == VoiceProviderKind.Kokoro ? "kokoro" : "qwen";
                    var repo = string.IsNullOrWhiteSpace(artifactId) ? DefaultRepository(provider) : artifactId!;
                    await runtime.EnsureEngineAsync(engine, repo, (stage, percent) => SetInstall(new VoiceInstallProgress(true, stage, name, percent, voiceId, null)), CancellationToken.None).ConfigureAwait(false);
                    var profile = new InstalledVoiceProfile(voiceId, provider, name, repo, speaker, runtime.ModelDirectory(engine, repo), DateTimeOffset.UtcNow);
                    await MutateAsync(state =>
                    {
                        state.InstalledVoices.RemoveAll(x => x.Provider == provider && x.Id == voiceId);
                        state.InstalledVoices.Add(profile);
                        state.SelectedProvider = provider;
                        state.ActiveVoiceId = voiceId;
                        state.ActiveVoiceName = name;
                        return Task.CompletedTask;
                    }, CancellationToken.None).ConfigureAwait(false);
                    await SaveSelectionAsync(provider, voiceId, name, repo, speaker, CancellationToken.None).ConfigureAwait(false);
                    SetInstall(new VoiceInstallProgress(false, "Установка завершена", name, 100, voiceId, null));
                }
                catch (Exception error)
                {
                    SetInstall(new VoiceInstallProgress(false, "Ошибка установки", name, 0, voiceId, error.Message));
                }
            }, CancellationToken.None);
        }

        return Task.FromResult(new VoiceOperationResult(true, "Установка голоса началась. Прогресс виден в настройках."));
    }

    public async Task<VoiceOperationResult> SelectVoiceAsync(string voiceId, VoiceProviderKind provider, string? artifactId, string? speaker, string? name, CancellationToken cancellationToken)
    {
        var state = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        var installed = state.InstalledVoices.FirstOrDefault(x => x.Id == voiceId && x.Provider == provider);
        if (provider is VoiceProviderKind.ElevenLabs or VoiceProviderKind.FishAudio)
        {
            if (!HasKey(provider)) return new VoiceOperationResult(false, "Сначала сохраните API-ключ " + provider + ".");
            if (installed is null) return new VoiceOperationResult(false, "Сначала подключите этот голос.");
            artifactId = speaker = null;
        }
        if (installed is null && provider is VoiceProviderKind.Kokoro or VoiceProviderKind.Qwen3 or VoiceProviderKind.ElevenLabs or VoiceProviderKind.FishAudio)
            return new VoiceOperationResult(false, "Сначала установите этот голос.");

        var displayName = installed?.Name ?? name ?? voiceId;
        await MutateAsync(item =>
        {
            item.SelectedProvider = provider;
            item.ActiveVoiceId = voiceId;
            item.ActiveVoiceName = displayName;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        await SaveSelectionAsync(provider, voiceId, displayName, artifactId ?? installed?.ArtifactId, speaker ?? installed?.Speaker, cancellationToken).ConfigureAwait(false);
        return new VoiceOperationResult(true, "Голос выбран: " + displayName);
    }

    public async Task<VoiceOperationResult> PreviewVoiceAsync(string voiceId, VoiceProviderKind provider, CancellationToken cancellationToken)
    {
        var state = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        var installed = state.InstalledVoices.FirstOrDefault(x => x.Id == voiceId && x.Provider == provider);
        if (installed is null) return new VoiceOperationResult(false, "Сначала установите этот голос.");
        if (provider is not (VoiceProviderKind.Kokoro or VoiceProviderKind.Qwen3)) return new VoiceOperationResult(false, "Для этого provider preview доступен через встроенный audio preview или системный тест озвучки.");
        if (string.IsNullOrWhiteSpace(installed.ArtifactId) || string.IsNullOrWhiteSpace(installed.Speaker)) return new VoiceOperationResult(false, "В installed voice profile отсутствуют artifact или speaker.");
        var engine = provider == VoiceProviderKind.Kokoro ? "kokoro" : "qwen";
        var backend = new PythonVoiceSpeechBackend(runtime, engine, installed.ArtifactId, installed.Speaker, provider == VoiceProviderKind.Kokoro ? "Kokoro local" : "Qwen3-TTS local");
        if (!backend.IsAvailable(out var reason)) return new VoiceOperationResult(false, reason ?? "Voice runtime недоступен.");
        if (!OperatingSystem.IsWindows()) return new VoiceOperationResult(false, "Preview local voices сейчас поддерживается на Windows.");
        var result = await backend.SpeakAsync("Привет. Это пример голоса " + installed.Name + " в Артасе.", 0, cancellationToken).ConfigureAwait(false);
        return result.Status == SpeechSynthesisStatus.Spoken
            ? new VoiceOperationResult(true, "Preview голоса воспроизведён.")
            : new VoiceOperationResult(false, result.Message);
    }

    public async Task<VoiceOperationResult> SetFishFreeAsync(bool free, CancellationToken cancellationToken)
    {
        await configStore.SavePatchAsync(new Dictionary<string,JsonNode?> { ["fish_free"] = free }, cancellationToken).ConfigureAwait(false);
        if (runtimeSettings is not null) runtimeSettings["fish_free"] = free;
        return new(true, free ? "Выбран S3 Pro Free. Платных повторов не будет." : "Выбран S3 Pro с оплатой по тарифу API.");
    }

    public async Task<VoiceOperationResult> FishBalanceAsync(CancellationToken cancellationToken)
    {
        if (!TryReadKey(VoiceProviderKind.FishAudio,out var key,out var error)) return new(false,error);
        using var request = new HttpRequestMessage(HttpMethod.Get,"https://api.fish.audio/wallet/self/api-credit");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",key);
        try
        {
            using var response = await httpClient.SendAsync(request,cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new(false,FishAudioSpeechBackend.FailureReason(response));
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (json is JsonObject account && decimal.TryParse(account["credit"]?.ToString(),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var credit))
                return new(true, $"Баланс API Fish Audio — {credit:0.########} USD. Кредиты сайта учитываются отдельно.");
            return new(false,"Fish Audio не сообщил баланс API.");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new(false,"Не удалось проверить баланс API Fish Audio. Проверьте подключение.");
        }
    }

    public async Task<VoiceOperationResult> SetApiKeyAsync(VoiceProviderKind provider, string apiKey, CancellationToken cancellationToken)
    {
        if (!TryCredentialKey(provider, out var keyName, out var providerTitle)) return new(false, "Этот провайдер не использует API-ключ.");
        apiKey = (apiKey ?? string.Empty).Trim();
        if (apiKey.Length is < 12 or > 1024 || apiKey.Any(c => c is < '!' or > '~'))
            return new(false, "Введите полный API-ключ " + providerTitle + ".");
        if (!credentials.IsAvailable) return new(false, "Системное защищённое хранилище недоступно.");
        if (provider == VoiceProviderKind.FishAudio)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.fish.audio/model?page_size=1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            try
            {
                using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return new(false, FishAudioSpeechBackend.FailureReason(response));
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return new(false, "Не удалось проверить ключ FishAudio. Проверьте подключение и повторите попытку.");
            }
        }
        return credentials.TryWrite(keyName, apiKey, out _)
            ? new(true, "API-ключ " + providerTitle + " сохранён в системном хранилище.")
            : new(false, "Не удалось сохранить API-ключ. Проверьте системное хранилище.");
    }

    public Task<VoiceOperationResult> ClearApiKeyAsync(VoiceProviderKind provider, CancellationToken cancellationToken)
    {
        if (!TryCredentialKey(provider, out var keyName, out var providerTitle)) return Task.FromResult(new VoiceOperationResult(false, "Этот provider не использует API key."));
        return Task.FromResult(credentials.TryDelete(keyName, out var failure)
            ? new VoiceOperationResult(true, "API key " + providerTitle + " удалён.")
            : new VoiceOperationResult(false, "Не удалось удалить API key: " + failure));
    }

    private async Task<VoiceOperationResult> InstallElevenLabsAsync(string voiceId, string? publicOwnerId, string name, CancellationToken cancellationToken)
    {
        if (!TryReadKey(VoiceProviderKind.ElevenLabs, out var key, out var error)) return new VoiceOperationResult(false, error);
        if (string.IsNullOrWhiteSpace(publicOwnerId)) return new VoiceOperationResult(false, "У voice library item отсутствует public owner id.");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.elevenlabs.io/v1/voices/add/" + Uri.EscapeDataString(publicOwnerId) + "/" + Uri.EscapeDataString(voiceId));
        request.Headers.Add("xi-api-key", key);
        request.Content = JsonContent.Create(new { new_name = name, bookmarked = true });
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return new VoiceOperationResult(false, "ElevenLabs не добавил голос: " + Short(body));
        var accountVoiceId = voiceId;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("voice_id", out var id) && id.GetString() is { Length: > 0 } parsed) accountVoiceId = parsed;
        }
        catch (JsonException) { }

        await MutateAsync(state =>
        {
            state.InstalledVoices.RemoveAll(x => x.Provider == VoiceProviderKind.ElevenLabs && x.Id == accountVoiceId);
            state.InstalledVoices.Add(new InstalledVoiceProfile(accountVoiceId, VoiceProviderKind.ElevenLabs, name, null, null, null, DateTimeOffset.UtcNow));
            state.SelectedProvider = VoiceProviderKind.ElevenLabs;
            state.ActiveVoiceId = accountVoiceId;
            state.ActiveVoiceName = name;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        await SaveSelectionAsync(VoiceProviderKind.ElevenLabs, accountVoiceId, name, null, null, cancellationToken).ConfigureAwait(false);
        return new VoiceOperationResult(true, "Голос ElevenLabs подключён и выбран: " + name);
    }

    private async Task<VoiceOperationResult> InstallFishAudioAsync(string voiceId, string name, CancellationToken cancellationToken)
    {
        if (!TryReadKey(VoiceProviderKind.FishAudio, out var key, out var error)) return new VoiceOperationResult(false, error);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.fish.audio/model/" + Uri.EscapeDataString(voiceId));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return new VoiceOperationResult(false, "FishAudio не нашёл этот голос в Voice Library.");
        if (!response.IsSuccessStatusCode) return new VoiceOperationResult(false, FishAudioSpeechBackend.FailureReason(response));

        var voiceName = name;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("_id", out var id) ||
                id.ValueKind != JsonValueKind.String || id.GetString() != voiceId)
                return new(false, "FishAudio не подтвердил выбранный голос. Обновите поиск.");
            if (root.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && !string.Equals(type.GetString(), "tts", StringComparison.OrdinalIgnoreCase))
                return new VoiceOperationResult(false, "Эта FishAudio model не является TTS voice.");
            if (root.TryGetProperty("state", out var stateElement) && stateElement.ValueKind == JsonValueKind.String && !string.Equals(stateElement.GetString(), "trained", StringComparison.OrdinalIgnoreCase))
                return new VoiceOperationResult(false, "FishAudio voice ещё не обучен и не готов к синтезу.");
            if (root.TryGetProperty("dmca_taken_down", out var takenDown) && takenDown.ValueKind == JsonValueKind.True)
                return new VoiceOperationResult(false, "FishAudio снял этот голос с публикации, его нельзя подключить.");
            if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(title.GetString())) voiceName = title.GetString()!.Trim();
        }
        catch (JsonException)
        {
            return new VoiceOperationResult(false, "FishAudio вернул некорректное описание voice model.");
        }

        await MutateAsync(state =>
        {
            state.InstalledVoices.RemoveAll(x => x.Provider == VoiceProviderKind.FishAudio && x.Id == voiceId);
            state.InstalledVoices.Add(new InstalledVoiceProfile(voiceId, VoiceProviderKind.FishAudio, voiceName, null, null, null, DateTimeOffset.UtcNow));
            state.SelectedProvider = VoiceProviderKind.FishAudio;
            state.ActiveVoiceId = voiceId;
            state.ActiveVoiceName = voiceName;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        await SaveSelectionAsync(VoiceProviderKind.FishAudio, voiceId, voiceName, null, null, cancellationToken).ConfigureAwait(false);
        return new VoiceOperationResult(true, "Голос FishAudio подключён и выбран: " + voiceName);
    }

    private async Task<IReadOnlyList<VoiceCatalogItem>> SearchElevenLabsAsync(string query, VoiceState state, CancellationToken cancellationToken)
    {
        if (!TryReadKey(VoiceProviderKind.ElevenLabs, out var key, out _)) return [];
        var url = "https://api.elevenlabs.io/v1/shared-voices?page_size=30" + (query.Length == 0 ? string.Empty : "&search=" + Uri.EscapeDataString(query));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("xi-api-key", key);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty("voices", out var voices)) return [];
        var result = new List<VoiceCatalogItem>();
        foreach (var voice in voices.EnumerateArray().Take(30))
        {
            var id = voice.TryGetProperty("voice_id", out var vid) ? vid.GetString() ?? string.Empty : string.Empty;
            if (id.Length == 0) continue;
            string? Value(string property) => voice.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var name = Value("name") ?? id;
            var language = Value("language") ?? string.Empty;
            var detail = string.Join(' ', new[] { Value("gender"), Value("accent"), language }.Where(x => !string.IsNullOrWhiteSpace(x)));
            result.Add(new VoiceCatalogItem(id, VoiceProviderKind.ElevenLabs, name, detail, language, Value("gender"), Value("preview_url"), "https://elevenlabs.io/voice-library", null, null, Value("public_owner_id"), IsInstalled(state, id, VoiceProviderKind.ElevenLabs)));
        }

        return result;
    }

    private async Task<IReadOnlyList<VoiceCatalogItem>> SearchFishAudioAsync(string query, VoiceState state, CancellationToken cancellationToken)
    {
        if (!TryReadKey(VoiceProviderKind.FishAudio, out var key, out _)) return [];
        var url = "https://api.fish.audio/model?page_size=30&sort_by=score" + (query.Length == 0 ? string.Empty : "&title=" + Uri.EscapeDataString(query));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(FishAudioSpeechBackend.FailureReason(response));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("FishAudio вернул неполный каталог. Повторите поиск.");
        var result = new List<VoiceCatalogItem>();
        foreach (var voice in items.EnumerateArray().Take(30))
        {
            if (voice.ValueKind != JsonValueKind.Object) continue;
            if (voice.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && !string.Equals(type.GetString(), "tts", StringComparison.OrdinalIgnoreCase)) continue;
            if (voice.TryGetProperty("state", out var voiceState) && voiceState.ValueKind == JsonValueKind.String && !string.Equals(voiceState.GetString(), "trained", StringComparison.OrdinalIgnoreCase)) continue;
            if (voice.TryGetProperty("dmca_taken_down", out var takenDown) && takenDown.ValueKind == JsonValueKind.True) continue;
            var id = voice.TryGetProperty("_id", out var vid) && vid.ValueKind == JsonValueKind.String ? vid.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(id)) continue;
            string? Value(string property) => voice.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var tags = StringValues(voice, "tags");
            var languages = StringValues(voice, "languages");
            string? preview = null;
            if (voice.TryGetProperty("samples", out var samples) && samples.ValueKind == JsonValueKind.Array)
            {
                foreach (var sample in samples.EnumerateArray())
                {
                    if (sample.ValueKind == JsonValueKind.Object && sample.TryGetProperty("audio", out var audio) &&
                        audio.ValueKind == JsonValueKind.String && Uri.TryCreate(audio.GetString(), UriKind.Absolute, out var sampleUri) &&
                        IsFishAudioSample(sampleUri))
                    {
                        preview = sampleUri.AbsoluteUri;
                        break;
                    }
                }
            }

            var name = Value("title") ?? id;
            var language = languages.Length == 0 ? "multi" : string.Join(", ", languages);
            var tagText = string.Join(", ", tags.Take(5));
            var description = Value("description")?.Trim() ?? string.Empty;
            if (tagText.Length != 0) description = description.Length == 0 ? tagText : description + " · " + tagText;
            if (description.Length == 0) description = "Голос из FishAudio Voice Library";
            string? gender = tags.Any(x => string.Equals(x, "female", StringComparison.OrdinalIgnoreCase)) ? "female" : tags.Any(x => string.Equals(x, "male", StringComparison.OrdinalIgnoreCase)) ? "male" : null;
            var owner = voice.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object &&
                author.TryGetProperty("_id", out var ownerId) && ownerId.ValueKind == JsonValueKind.String ? ownerId.GetString() : null;
            result.Add(new VoiceCatalogItem(id, VoiceProviderKind.FishAudio, name, description, language, gender, preview, "https://fish.audio/m/" + Uri.EscapeDataString(id), null, null, owner, IsInstalled(state, id, VoiceProviderKind.FishAudio)));
        }

        return result;

        static string[] StringValues(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array) return [];
            var result = new List<string>();
            foreach (var value in values.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text) result.Add(text);
            }

            return result.ToArray();
        }
    }

    private static bool IsFishAudioSample(Uri uri)
    {
        if (uri is not { Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }) return false;
        if (uri.Host == "platform.r2.fish.audio") return true;
        // Signed sample links use an account-specific R2 host. Keep the bucket and path in sync with media-src.
        return uri.Host.EndsWith(".r2.cloudflarestorage.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/fish-platform-data/task/", StringComparison.Ordinal)
            && uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<IReadOnlyList<VoiceCatalogItem>> SearchHuggingFaceAsync(VoiceProviderKind provider, string query, VoiceState state, CancellationToken cancellationToken)
    {
        if (query.Trim().Length < 2) return [];
        var term = provider == VoiceProviderKind.Kokoro ? query + " kokoro" : query + " qwen3 tts";
        using var response = await httpClient.GetAsync("https://huggingface.co/api/models?search=" + Uri.EscapeDataString(term) + "&limit=12", cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var result = new List<VoiceCatalogItem>();
        foreach (var model in document.RootElement.EnumerateArray())
        {
            var id = model.TryGetProperty("id", out var mid) ? mid.GetString() ?? string.Empty : string.Empty;
            if (id.Length == 0) continue;
            var lower = id.ToLowerInvariant();
            var compatible = provider == VoiceProviderKind.Kokoro ? false : lower.Contains("qwen3") && lower.Contains("tts");
            result.Add(new VoiceCatalogItem("hf:" + id, provider, id, "Модель с Hugging Face" + (compatible ? string.Empty : " · требует проверки совместимости"), "multi", null, null, "https://huggingface.co/" + id, id, provider == VoiceProviderKind.Qwen3 ? "Vivian" : null, null, IsInstalled(state, "hf:" + id, provider), compatible, compatible ? null : provider == VoiceProviderKind.Kokoro ? "Community Kokoro checkpoint пока нельзя установить автоматически: Artas не может надёжно определить voicepack layout." : "Artas не скрывает риск несовместимости community checkpoint."));
        }

        return result;
    }

    private static IEnumerable<VoiceCatalogItem> CuratedCatalog(VoiceProviderKind provider)
    {
        if (provider == VoiceProviderKind.Kokoro)
        {
            foreach (var x in new[]
            {
                ("sveta", "Света", "русская студийная female voice · флагман kokoro-ru", "ru", "female"),
                ("masha", "Маша", "русская female voice · тот же checkpoint, другой voicepack", "ru", "female"),
                ("dima", "Дима", "русский male voice · отдельный checkpoint", "ru", "male"),
                ("af_bella", "Bella", "American female voice · тёплая нейтральная речь", "en-US", "female"),
                ("af_sarah", "Sarah", "American female voice · спокойная дикция", "en-US", "female"),
                ("af_nova", "Nova", "American female voice · выразительная современная речь", "en-US", "female"),
                ("af_river", "River", "American neutral voice · спокойный тембр", "en-US", null),
                ("am_adam", "Adam", "American male voice · низкий уверенный тон", "en-US", "male"),
                ("am_michael", "Michael", "American male voice · чистая нейтральная речь", "en-US", "male"),
                ("am_liam", "Liam", "American male voice · молодой естественный тон", "en-US", "male"),
                ("am_onyx", "Onyx", "American male voice · глубокий тембр", "en-US", "male"),
                ("bf_emma", "Emma", "British female voice · мягкий британский акцент", "en-GB", "female"),
                ("bf_isabella", "Isabella", "British female voice · чистое повествование", "en-GB", "female"),
                ("bm_george", "George", "British male voice · спокойный британский акцент", "en-GB", "male"),
                ("bm_lewis", "Lewis", "British male voice · уверенная нейтральная речь", "en-GB", "male"),
            })
            {
                var russian = x.Item1 is "sveta" or "masha" or "dima";
                yield return new VoiceCatalogItem("kokoro:" + x.Item1, VoiceProviderKind.Kokoro, x.Item2, x.Item3, x.Item4, x.Item5, null, russian ? "https://huggingface.co/zaakirio/kokoro-ru" : "https://huggingface.co/hexgrad/Kokoro-82M", russian ? "zaakirio/kokoro-ru" : "hexgrad/Kokoro-82M", x.Item1, null, false);
            }
        }
        else if (provider == VoiceProviderKind.Qwen3)
        {
            foreach (var x in new[]
            {
                ("Vivian", "яркая молодая female voice"), ("Serena", "тёплая мягкая female voice"), ("Uncle_Fu", "зрелый male voice с низким тембром"),
                ("Dylan", "молодой Beijing male voice"), ("Eric", "энергичный Chengdu male voice"), ("Ryan", "динамичный English male voice"),
                ("Aiden", "солнечный American male voice"), ("Ono_Anna", "игривая Japanese female voice"), ("Sohee", "тёплая Korean female voice"),
            })
            {
                yield return new VoiceCatalogItem("qwen3:" + x.Item1, VoiceProviderKind.Qwen3, x.Item1, x.Item2 + " · русский и 10 языков", "multi", null, null, "https://huggingface.co/Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice", "Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice", x.Item1, null, false);
            }
        }
    }

    private static string DefaultRepository(VoiceProviderKind provider) => provider == VoiceProviderKind.Kokoro ? "hexgrad/Kokoro-82M" : "Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice";
    private static bool IsInstalled(VoiceState state, string id, VoiceProviderKind provider) => state.InstalledVoices.Any(x => x.Id == id && x.Provider == provider);
    private bool HasKey(VoiceProviderKind provider) => TryReadKey(provider, out _, out _);

    private static bool TryCredentialKey(VoiceProviderKind provider, out string keyName, out string providerTitle)
    {
        switch (provider)
        {
            case VoiceProviderKind.ElevenLabs:
                keyName = ElevenLabsSpeechBackend.KeyName;
                providerTitle = "ElevenLabs";
                return true;
            case VoiceProviderKind.FishAudio:
                keyName = FishAudioSpeechBackend.KeyName;
                providerTitle = "FishAudio";
                return true;
            default:
                keyName = string.Empty;
                providerTitle = string.Empty;
                return false;
        }
    }

    private bool TryReadKey(VoiceProviderKind provider, out string key, out string error)
    {
        if (!TryCredentialKey(provider, out var keyName, out var providerTitle))
        {
            key = string.Empty;
            error = "Этот provider не использует API key.";
            return false;
        }

        var result = credentials.Read(keyName);
        if (result.Status == ISecureCredentialStore.ReadStatus.Found && !string.IsNullOrWhiteSpace(result.Value))
        {
            key = result.Value;
            error = string.Empty;
            return true;
        }

        key = string.Empty;
        error = result.Status == ISecureCredentialStore.ReadStatus.NotFound ? "Сначала сохраните API key " + providerTitle + "." : "Не удалось прочитать API key: " + result.Error;
        return false;
    }

    private async Task SaveSelectionAsync(VoiceProviderKind provider, string voiceId, string name, string? artifactId, string? speaker, CancellationToken cancellationToken)
    {
        await configStore.SavePatchAsync(new Dictionary<string, JsonNode?>
        {
            ["voice_provider"] = ProviderName(provider), ["voice_id"] = voiceId, ["voice_name"] = name, ["voice_artifact"] = artifactId, ["voice_speaker"] = speaker,
        }, cancellationToken).ConfigureAwait(false);
        if (runtimeSettings is not null)
        {
            runtimeSettings["voice_provider"] = ProviderName(provider);
            runtimeSettings["voice_id"] = voiceId;
            runtimeSettings["voice_name"] = name;
            runtimeSettings["voice_artifact"] = artifactId;
            runtimeSettings["voice_speaker"] = speaker;
        }
    }

    private static string ProviderName(VoiceProviderKind provider) => provider.ToString().ToLowerInvariant();
    private VoiceInstallProgress CurrentInstall() { lock (_installLock) return _install; }
    private void SetInstall(VoiceInstallProgress value) { lock (_installLock) _install = value; }

    private async Task<VoiceState> LoadStateAsync(CancellationToken cancellationToken)
    {
        await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_statePath)) return new VoiceState();
            if (JsonNode.Parse(await File.ReadAllTextAsync(_statePath, cancellationToken).ConfigureAwait(false)) is not JsonObject node) return new VoiceState();
            var state = new VoiceState
            {
                SelectedProvider = Enum.TryParse<VoiceProviderKind>(node["selected_provider"]?.GetValue<string>(), true, out var provider) ? provider : VoiceProviderKind.System,
                ActiveVoiceId = node["active_voice_id"]?.GetValue<string>() ?? string.Empty,
                ActiveVoiceName = node["active_voice_name"]?.GetValue<string>() ?? string.Empty,
            };
            if (node["installed"] is JsonArray installed)
            {
                foreach (var item in installed.OfType<JsonObject>())
                {
                    if (!Enum.TryParse<VoiceProviderKind>(item["provider"]?.GetValue<string>(), true, out var itemProvider)) continue;
                    state.InstalledVoices.Add(new InstalledVoiceProfile(
                        item["id"]?.GetValue<string>() ?? string.Empty, itemProvider, item["name"]?.GetValue<string>() ?? string.Empty,
                        item["artifact_id"]?.GetValue<string>(), item["speaker"]?.GetValue<string>(), item["local_path"]?.GetValue<string>(),
                        DateTimeOffset.TryParse(item["installed_utc"]?.GetValue<string>(), out var time) ? time : DateTimeOffset.UtcNow));
                }
            }

            return state;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { return new VoiceState(); }
        finally { _stateGate.Release(); }
    }

    private async Task MutateAsync(Func<VoiceState, Task> mutation, CancellationToken cancellationToken)
    {
        var state = await LoadStateAsync(cancellationToken).ConfigureAwait(false);
        await mutation(state).ConfigureAwait(false);
        var root = new JsonObject
        {
            ["selected_provider"] = state.SelectedProvider.ToString(), ["active_voice_id"] = state.ActiveVoiceId, ["active_voice_name"] = state.ActiveVoiceName,
            ["installed"] = new JsonArray(state.InstalledVoices.Select(item => (JsonNode?)new JsonObject
            {
                ["id"] = item.Id, ["provider"] = item.Provider.ToString(), ["name"] = item.Name, ["artifact_id"] = item.ArtifactId,
                ["speaker"] = item.Speaker, ["local_path"] = item.LocalPath, ["installed_utc"] = item.InstalledUtc.ToString("O"),
            }).ToArray()),
        };
        await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var tmp = _statePath + ".tmp";
            await File.WriteAllTextAsync(tmp, root.ToJsonString(JsonOptions), cancellationToken).ConfigureAwait(false);
            File.Move(tmp, _statePath, true);
        }
        finally { _stateGate.Release(); }
    }

    public void Dispose() => _stateGate.Dispose();

    private static string Short(string text) => text.Length <= 240 ? text : text[..240];

    private sealed class VoiceState
    {
        public VoiceProviderKind SelectedProvider { get; set; } = VoiceProviderKind.System;
        public string ActiveVoiceId { get; set; } = string.Empty;
        public string ActiveVoiceName { get; set; } = string.Empty;
        public List<InstalledVoiceProfile> InstalledVoices { get; } = [];
    }
}
