using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Audio;
using Artas.Core.Tests.Integrations;
using Artas.Infrastructure.Audio;
using Artas.Infrastructure.Configuration;
using Xunit;

namespace Artas.Core.Tests.Audio;

public sealed class VoiceCenterFishAudioTests
{
    private const string ApiKey = "fish-test-key-123456";

    [Fact]
    public async Task FishAudioSearchUsesBearerKeyAndMapsLibraryItems()
    {
        const string response = """
        {
          "items": [
            {
              "_id": "voice-one",
              "type": "tts",
              "title": "Sarah",
              "description": "An engaged speaker.",
              "state": "trained",
              "tags": ["female", "narration"],
              "samples": [{ "audio": "https://platform.r2.fish.audio/task/sample.mp3" }],
              "languages": ["en", "ru"],
              "visibility": "public"
            }
          ],
          "has_more": false
        }
        """;
        var handler = new FishAudioHandler(_ => JsonResponse(response));
        using var fixture = new Fixture(handler);

        var keyResult = await fixture.Center.SetApiKeyAsync(VoiceProviderKind.FishAudio, ApiKey, CancellationToken.None);
        Assert.True(keyResult.Success, keyResult.Message);
        var results = await fixture.Center.SearchAsync(VoiceProviderKind.FishAudio, "narration", CancellationToken.None);

        var voice = Assert.Single(results);
        Assert.Equal("voice-one", voice.Id);
        Assert.Equal(VoiceProviderKind.FishAudio, voice.Provider);
        Assert.Equal("Sarah", voice.Name);
        Assert.Equal("en, ru", voice.Language);
        Assert.Equal("female", voice.Gender);
        Assert.Equal("https://platform.r2.fish.audio/task/sample.mp3", voice.PreviewUrl);
        Assert.Equal("https://fish.audio/m/voice-one", voice.SourceUrl);
        Assert.True(voice.Compatible);
        Assert.Contains("engaged speaker", voice.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("narration", voice.Description, StringComparison.OrdinalIgnoreCase);

        var request = Assert.Single(handler.Requests.Where(x => x.Url.Contains("title=", StringComparison.Ordinal)));
        Assert.Equal("GET", request.Method);
        Assert.Equal("Bearer " + ApiKey, request.Authorization);
        Assert.Contains("page_size=30", request.Url, StringComparison.Ordinal);
        Assert.Contains("sort_by=score", request.Url, StringComparison.Ordinal);
        Assert.Contains("title=narration", request.Url, StringComparison.Ordinal);

        var snapshot = await fixture.Center.GetSnapshotAsync(CancellationToken.None);
        Assert.True(snapshot.FishAudioKeyConfigured);
        Assert.False(snapshot.ElevenLabsKeyConfigured);
        Assert.DoesNotContain(ApiKey, JsonSerializer.Serialize(snapshot), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FishAudioInstallValidatesVoiceAndPersistsSelectionWithoutWritingKeyToConfig()
    {
        const string response = """
        {
          "_id": "voice-one",
          "type": "tts",
          "title": "Sarah",
          "state": "trained",
          "visibility": "public"
        }
        """;
        var handler = new FishAudioHandler(_ => JsonResponse(response));
        using var fixture = new Fixture(handler);
        Assert.True((await fixture.Center.SetApiKeyAsync(VoiceProviderKind.FishAudio, ApiKey, CancellationToken.None)).Success);

        var result = await fixture.Center.InstallAsync("voice-one", VoiceProviderKind.FishAudio, null, null, null, "Ignored local copy", CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Contains("Sarah", result.Message, StringComparison.Ordinal);
        var snapshot = await fixture.Center.GetSnapshotAsync(CancellationToken.None);
        Assert.Equal(VoiceProviderKind.FishAudio, snapshot.SelectedProvider);
        Assert.Equal("voice-one", snapshot.ActiveVoiceId);
        Assert.Equal("Sarah", snapshot.ActiveVoiceName);
        Assert.Contains(snapshot.InstalledVoices, item => item.Provider == VoiceProviderKind.FishAudio && item.Id == "voice-one" && item.Name == "Sarah");
        Assert.Equal("fishaudio", fixture.RuntimeSettings["voice_provider"]?.GetValue<string>());
        Assert.Equal("voice-one", fixture.RuntimeSettings["voice_id"]?.GetValue<string>());

        var configText = await File.ReadAllTextAsync(fixture.ConfigPath, CancellationToken.None);
        using var config = JsonDocument.Parse(configText);
        Assert.Equal("fishaudio", config.RootElement.GetProperty("voice_provider").GetString());
        Assert.Equal("voice-one", config.RootElement.GetProperty("voice_id").GetString());
        Assert.DoesNotContain(ApiKey, configText, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiKey, await File.ReadAllTextAsync(fixture.VoiceStatePath, CancellationToken.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FishAudioInstallRejectsUntrainedModelBeforeSelection()
    {
        const string response = """
        {
          "_id": "voice-one",
          "type": "tts",
          "title": "Training voice",
          "state": "training",
          "visibility": "public"
        }
        """;
        var handler = new FishAudioHandler(_ => JsonResponse(response));
        using var fixture = new Fixture(handler);
        Assert.True((await fixture.Center.SetApiKeyAsync(VoiceProviderKind.FishAudio, ApiKey, CancellationToken.None)).Success);

        var result = await fixture.Center.InstallAsync("voice-one", VoiceProviderKind.FishAudio, null, null, null, "Training voice", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("не обучен", result.Message, StringComparison.OrdinalIgnoreCase);
        var snapshot = await fixture.Center.GetSnapshotAsync(CancellationToken.None);
        Assert.Empty(snapshot.InstalledVoices);
        Assert.NotEqual(VoiceProviderKind.FishAudio, snapshot.SelectedProvider);
    }

    [Fact]
    public async Task FishAudioTtsRequestMatchesPublicApiContractAndKeepsKeyOutOfBody()
    {
        using var request = FishAudioSpeechBackend.CreateTtsRequest(ApiKey, "voice-one", "Привет, это Артас.", 5);

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.fish.audio/v1/tts", request.RequestUri?.ToString());
        Assert.Equal("Bearer " + ApiKey, request.Headers.Authorization?.ToString());
        Assert.True(request.Headers.TryGetValues("model", out var models));
        Assert.Equal("s3-pro", Assert.Single(models));
        var body = await request.Content!.ReadAsStringAsync(CancellationToken.None);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("Привет, это Артас.", document.RootElement.GetProperty("text").GetString());
        Assert.Equal("voice-one", document.RootElement.GetProperty("reference_id").GetString());
        Assert.Equal("mp3", document.RootElement.GetProperty("format").GetString());
        Assert.Equal(1.125, document.RootElement.GetProperty("prosody").GetProperty("speed").GetDouble(), precision: 3);
        Assert.DoesNotContain(ApiKey, body, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolverReturnsFishAudioBackendForSelectedFishAudioVoice()
    {
        var root = Path.Combine(Path.GetTempPath(), "artas-fish-resolver-" + Guid.NewGuid().ToString("N"));
        var settings = new JsonObject
        {
            ["voice_provider"] = "fishaudio",
            ["voice_id"] = "voice-one",
        };
        using var client = new HttpClient();
        var resolver = new VoiceSpeechBackendResolver(settings, new VoicePythonRuntime(root), new MemorySecureCredentialStore(), client);

        var backend = resolver.Resolve();

        var fish = Assert.IsType<FishAudioSpeechBackend>(backend);
        Assert.False(fish.IsAvailable(out var reason));
        Assert.Contains("API key FishAudio", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectedReplacementKeepsOldKeyAndClearingItLeavesElevenLabsConnected()
    {
        var handler = new FishAudioHandler(request => request.Headers.Authorization?.Parameter == ApiKey
            ? JsonResponse("""{"items":[]}""") : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var fixture = new Fixture(handler);
        var center = fixture.Center;
        var token = CancellationToken.None;
        Assert.True((await center.SetApiKeyAsync(VoiceProviderKind.ElevenLabs, "eleven-test-value", token)).Success);
        Assert.True((await center.SetApiKeyAsync(VoiceProviderKind.FishAudio, ApiKey, token)).Success);
        Assert.False((await center.SetApiKeyAsync(VoiceProviderKind.FishAudio, "rejected-test-value", token)).Success);
        await center.SearchAsync(VoiceProviderKind.FishAudio, "test", token);
        Assert.Equal("Bearer " + ApiKey, handler.Requests[^1].Authorization);
        Assert.True((await center.ClearApiKeyAsync(VoiceProviderKind.FishAudio, token)).Success);
        var snapshot = await center.GetSnapshotAsync(token);
        Assert.True(snapshot.ElevenLabsKeyConfigured);
        Assert.False(snapshot.FishAudioKeyConfigured);
        var count = handler.Requests.Count;
        Assert.Empty(await center.SearchAsync(VoiceProviderKind.FishAudio, "", token));
        Assert.Equal(count, handler.Requests.Count);
    }

    [Fact]
    public async Task MalformedItemsAndUntrustedSamplesDoNotBreakSearchOrChangeActiveVoice()
    {
        const string json = """
            {"items":[null,{},{"_id":null},{"_id":"second","tags":null,"languages":null,
              "samples":[null,{"audio":"https://outside.invalid/sample.mp3"}]}]}
            """;
        using var fixture = new Fixture(new FishAudioHandler(_ => JsonResponse(json)));
        var center = fixture.Center;
        var token = CancellationToken.None;
        await center.SetApiKeyAsync(VoiceProviderKind.FishAudio, ApiKey, token);
        var item = Assert.Single(await center.SearchAsync(VoiceProviderKind.FishAudio, "", token));
        Assert.Equal("second", item.Id);
        Assert.Null(item.PreviewUrl);
        Assert.False((await center.InstallAsync(item.Id, item.Provider, null, null, null, item.Name, token)).Success);
        Assert.Equal(VoiceProviderKind.System, (await center.GetSnapshotAsync(token)).SelectedProvider);
        Assert.Empty(fixture.RuntimeSettings);
    }

    [Fact]
    public async Task SignedAudioUsesOnlyTheFishSampleBucketAndPreservesQuery()
    {
        const string url = "https://media.r2.cloudflarestorage.com/fish-platform-data/task/sample.mp3?expires=3600&test=1";
        const string json = $$"""
            {"items":[{"_id":"one","author":{"_id":"public-owner"},"samples":[
              {"audio":"https://media.r2.cloudflarestorage.com/unrelated/task/file.mp3"},
              {"audio":"{{url}}"}]}]}
            """;
        using var fixture = new Fixture(new FishAudioHandler(_ => JsonResponse(json)));
        await fixture.Center.SetApiKeyAsync(VoiceProviderKind.FishAudio, ApiKey, CancellationToken.None);
        var item = Assert.Single(await fixture.Center.SearchAsync(VoiceProviderKind.FishAudio, "", CancellationToken.None));
        Assert.Equal(url, item.PreviewUrl);
        Assert.Equal("public-owner", item.PublicOwnerId);
    }

    [Fact]
    public async Task BalanceAndFreeSelectionAreIndependentOfAppCredits()
    {
        using var fixture = new Fixture(new FishAudioHandler(request =>
            request.RequestUri!.AbsolutePath == "/wallet/self/api-credit"
                ? JsonResponse("""{"credit":"0.00"}""") : JsonResponse("""{"items":[]}""")));
        var center = fixture.Center;
        await center.SetApiKeyAsync(VoiceProviderKind.FishAudio,ApiKey,CancellationToken.None);
        var balance = await center.FishBalanceAsync(CancellationToken.None);
        Assert.True(balance.Success);
        Assert.Contains("0 USD",balance.Message);
        await center.SetFishFreeAsync(true,CancellationToken.None);
        Assert.True((await center.GetSnapshotAsync(CancellationToken.None)).FishFree);
        using var request = FishAudioSpeechBackend.CreateTtsRequest(ApiKey,"id","Тест",0,true);
        Assert.Equal("s3-pro-free", Assert.Single(request.Headers.GetValues("model")));
        using var response = new HttpResponseMessage(HttpStatusCode.PaymentRequired);
        Assert.Contains("402", FishAudioSpeechBackend.FailureReason(response));
        response.Headers.Add("x-fish-error-code","api_key_spend_limit_exceeded");
        Assert.Contains("лимита расходов", FishAudioSpeechBackend.FailureReason(response));
    }

    [Fact]
    public async Task FishAudioDoesNotSpeakOrEchoResponseOnFailureOrCancellation()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new MemorySecureCredentialStore();
        Assert.True(store.TryWrite(FishAudioSpeechBackend.KeyName, ApiKey, out _));
        var handler = new FishAudioHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(ApiKey) });
        using var client = new HttpClient(handler);
        var backend = new FishAudioSpeechBackend(client, store, "voice-one");
        var failure = await backend.SpeakAsync("Sample", 0, CancellationToken.None);
        Assert.Equal(SpeechSynthesisStatus.Failed, failure.Status);
        Assert.DoesNotContain(ApiKey, failure.Message, StringComparison.Ordinal);
        var cancelled = await backend.SpeakAsync("Sample", 0, new CancellationToken(true));
        Assert.Equal(SpeechSynthesisStatus.Cancelled, cancelled.Status);
        Assert.Single(handler.Requests);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class Fixture : IDisposable
    {
        private readonly HttpClient _client;
        private readonly ArtasConfigStore _config;
        private readonly string _root;

        public Fixture(HttpMessageHandler handler)
        {
            _root = Path.Combine(Path.GetTempPath(), "artas-fish-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            ConfigPath = Path.Combine(_root, "config.json");
            VoiceStatePath = Path.Combine(_root, "voice_center.json");
            _client = new HttpClient(handler);
            _config = new ArtasConfigStore(ConfigPath);
            RuntimeSettings = new JsonObject();
            Center = new VoiceCenter(_client, _config, new MemorySecureCredentialStore(), _root, new VoicePythonRuntime(Path.Combine(_root, "runtime")), RuntimeSettings);
        }

        public VoiceCenter Center { get; }
        public JsonObject RuntimeSettings { get; }
        public string ConfigPath { get; }
        public string VoiceStatePath { get; }

        public void Dispose()
        {
            Center.Dispose();
            _config.Dispose();
            _client.Dispose();
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed record RecordedRequest(string Method, string Url, string? Authorization);

    private sealed class FishAudioHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(request.Method.Method, request.RequestUri?.ToString() ?? string.Empty, request.Headers.Authorization?.ToString()));
            return Task.FromResult(respond(request));
        }
    }
}
