using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Artas.AI.Contracts;
using Artas.AI.DeepSeek;
using Artas.AI.Providers;
using Artas.Core.Tests.Integrations;
using Artas.AI.Usage;
using Artas.Core.Configuration;
using Artas.Core.Errors;
using Artas.Core.Models;
using Artas.Core.Privacy;
using Artas.Infrastructure.Privacy;
using Xunit;

namespace Artas.Core.Tests.AI;

public sealed class DeepSeekReasoningProviderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "artas-deepseek-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SuccessUsesPrivacyGatewayAndRecordsOnlyUsageMetadata()
    {
        Directory.CreateDirectory(_directory);
        var usagePath = Path.Combine(_directory, "provider_usage.json");
        var handler = new FakeHandler(_ => JsonResponse("""{"choices":[{"message":{"content":"готово"}}],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}"""));
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        var provider = CreateProvider(handler, usagePath, "hybrid", out _);

        var response = await provider.CompleteAsync(new ReasoningRequest("hello " + secret, ReasoningMode.Api, false, false), CancellationToken.None);

        Assert.Equal("готово", response.Text);
        Assert.True(response.UsedExternalProvider);
        Assert.Equal(15, response.TotalTokens);
        Assert.True(response.PrivacyRedactions > 0);
        Assert.False(response.PrivacyMinimized);
        var body = Assert.IsType<StringContent>(handler.Requests.Single().Content).ReadAsStringAsync().GetAwaiter().GetResult();
        Assert.DoesNotContain(secret, body);
        Assert.Contains(PrivacyGateway.Redaction, body);
        Assert.Equal("Bearer", handler.Requests.Single().Headers.Authorization?.Scheme);
        var ledger = File.ReadAllText(usagePath);
        Assert.Contains("\"total_tokens\": 15", ledger);
        Assert.DoesNotContain("hello", ledger);
    }

    [Fact]
    public async Task StructuredOutputUsesJsonObjectResponseFormatWithoutSendingSchemaAsPayload()
    {
        var handler = new FakeHandler(_ => JsonResponse("""{"choices":[{"message":{"content":"{\"steps\":[]}"}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}"""));
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage-schema.json"), "hybrid", out _);

        var response = await provider.CompleteAsync(new ReasoningRequest("ordinary json plan", ReasoningMode.Api, false, false, ResponseJsonSchema: """{"type":"object"}"""), CancellationToken.None);

        Assert.Equal("""{"steps":[]}""", response.Text);
        var body = handler.Requests.Single().Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert.Contains("json_object", body);
        Assert.Contains("strict JSON generator", body);
        Assert.DoesNotContain("ResponseJsonSchema", body);
    }

    [Fact]
    public async Task OversizedStructuredSchemaIsRejectedBeforeAnyExternalRequest()
    {
        var handler = new FakeHandler(_ => JsonResponse("{}"));
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage-schema-oversized.json"), "hybrid", out _);

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false, ResponseJsonSchema: new string('x', 12001)), CancellationToken.None));

        Assert.Equal(ArtasErrorCode.InvalidInput, error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task LocalOnlyPrivacyBlocksBeforeAnyHttpRequest()
    {
        var handler = new FakeHandler(_ => JsonResponse("{}"));
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage.json"), "local_only", out _);

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false), CancellationToken.None));

        Assert.Equal(ArtasErrorCode.PrivacyBlocked, error.Code);
        Assert.Empty(handler.Requests);
    }


    [Fact]
    public async Task PrivacyFirstBlocksMemoryContextBeforeAnyHttpRequest()
    {
        var handler = new FakeHandler(_ => JsonResponse("{}"));
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage-memory.json"), "privacy_first", out _);

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false, ContainsMemoryContext: true), CancellationToken.None));

        Assert.Equal(ArtasErrorCode.PrivacyBlocked, error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TransientServerErrorRetriesOnceThenSucceeds()
    {
        var responses = 0;
        var handler = new FakeHandler(_ =>
        {
            responses++;
            return responses == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary") }
                : JsonResponse("""{"choices":[{"message":{"content":"ok"}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""");
        });
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage.json"), "hybrid", out _);

        var response = await provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false), CancellationToken.None);

        Assert.Equal("ok", response.Text);
        Assert.Equal(2, responses);
    }

    [Fact]
    public async Task RetriesUseOnePrivacyDecisionAndPreserveRunCorrelationInAudit()
    {
        Directory.CreateDirectory(_directory);
        var responses = 0;
        var handler = new FakeHandler(_ =>
        {
            responses++;
            return responses == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary") }
                : JsonResponse("""{"choices":[{"message":{"content":"ok"}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""");
        });
        var sink = new JsonLinesPrivacyAuditSink(Path.Combine(_directory, "privacy-retry.jsonl"));
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage-retry.json"), "hybrid", out _, privacyAuditSink: sink);

        var response = await provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false, CorrelationId: "run-abc"), CancellationToken.None);

        Assert.Equal("ok", response.Text);
        Assert.Equal(2, responses);
        var auditEvent = Assert.Single(sink.ReadRecent(10).Events);
        Assert.Equal("run-abc", auditEvent.CorrelationId);
        Assert.False(auditEvent.ContainsFileContext);
        Assert.False(auditEvent.ContainsMemoryContext);
        Assert.False(auditEvent.Minimized);
    }

    [Fact]
    public async Task NonTransientHttpErrorDoesNotRetryOrHideFailure()
    {
        var responses = 0;
        var handler = new FakeHandler(_ =>
        {
            responses++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("bad request") };
        });
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage.json"), "hybrid", out _);

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false), CancellationToken.None));

        Assert.Equal(ArtasErrorCode.CapabilityUnavailable, error.Code);
        Assert.Equal(1, responses);
    }

    [Fact]
    public async Task RuntimeDeepSeekModelSelectionAppliesImmediatelyAndThinkingDoesNotOverrideIt()
    {
        var handler = new FakeHandler(_ => JsonResponse("""{"choices":[{"message":{"content":"ok"}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}"""));
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage-runtime-model.json"), "hybrid", out _, runtimeSettings);

        await provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, ThinkingEnabled: true, PrivacySensitive: false), CancellationToken.None);
        runtimeSettings.Update(new RuntimeReasoningSettingsSnapshot(false, true, RuntimeReasoningSettings.DeepSeekReasonerModel));
        await provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, ThinkingEnabled: false, PrivacySensitive: false), CancellationToken.None);

        Assert.Equal(RuntimeReasoningSettings.DeepSeekChatModel, RequestModel(handler.Requests[0]));
        Assert.Equal(RuntimeReasoningSettings.DeepSeekReasonerModel, RequestModel(handler.Requests[1]));
    }

    [Fact]
    public async Task RuntimeDeepSeekDisableBlocksBeforeAnyHttpRequest()
    {
        var handler = new FakeHandler(_ => JsonResponse("{}"));
        var runtimeSettings = new RuntimeReasoningSettings(ArtasConfigValidator.CreateDefaults());
        var provider = CreateProvider(handler, Path.Combine(_directory, "usage-runtime-disabled.json"), "hybrid", out _, runtimeSettings);
        runtimeSettings.Update(new RuntimeReasoningSettingsSnapshot(false, false, RuntimeReasoningSettings.DeepSeekChatModel));

        var error = await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false), CancellationToken.None));

        Assert.Equal(ArtasErrorCode.PrivacyBlocked, error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SelectedOpenAiCompatibleProviderUsesExactEndpointModelAndSecureCredential()
    {
        Directory.CreateDirectory(_directory);
        var usagePath = Path.Combine(_directory, "provider_usage_custom.json");
        var handler = new FakeHandler(_ => JsonResponse("""{"choices":[{"message":{"content":"custom ok"}}],"usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}"""));
        var provider = CreateProvider(handler, usagePath, "hybrid", out var settings, runtimeReasoningSettings: null, privacyAuditSink: null, apiProviderCatalog: out var catalog);
        var definition = new OpenAiCompatibleProviderDefinition(
            "openai",
            "OpenAI",
            "https://api.openai.com/v1/chat/completions",
            "gpt-4.1-mini",
            0.4m,
            1.6m,
            90,
            true);
        await catalog.UpsertAsync(definition, CancellationToken.None);
        await catalog.SetKeyAsync(definition.Id, "sk-custom-12345678901234567890", persist: true, CancellationToken.None);
        await catalog.SelectAsync(definition.Id, CancellationToken.None);

        var response = await provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false), CancellationToken.None);

        Assert.Equal("custom ok", response.Text);
        Assert.Equal(definition.Endpoint, handler.Requests.Single().RequestUri!.AbsoluteUri);
        Assert.Equal("gpt-4.1-mini", RequestModel(handler.Requests.Single()));
        Assert.Equal("sk-custom-12345678901234567890", handler.Requests.Single().Headers.Authorization?.Parameter);
        var ledger = File.ReadAllText(usagePath);
        Assert.Contains("openai", ledger);
        Assert.DoesNotContain("sk-custom", ledger);
    }

    [Fact]
    public async Task CorruptUsageLedgerBlocksBeforeHttpRequest()
    {
        Directory.CreateDirectory(_directory);
        var usagePath = Path.Combine(_directory, "provider_usage.json");
        File.WriteAllText(usagePath, "not json");
        var handler = new FakeHandler(_ => JsonResponse("{}"));
        var provider = CreateProvider(handler, usagePath, "hybrid", out _);

        await Assert.ThrowsAsync<ArtasException>(() => provider.CompleteAsync(new ReasoningRequest("ordinary", ReasoningMode.Api, false, false), CancellationToken.None));

        Assert.Empty(handler.Requests);
    }

    private static DeepSeekReasoningProvider CreateProvider(FakeHandler handler, string usagePath, string privacyMode, out JsonObject settings, RuntimeReasoningSettings? runtimeReasoningSettings = null, IPrivacyAuditSink? privacyAuditSink = null)
        => CreateProvider(handler, usagePath, privacyMode, out settings, runtimeReasoningSettings: runtimeReasoningSettings, privacyAuditSink: privacyAuditSink, apiProviderCatalog: out _);

    private static DeepSeekReasoningProvider CreateProvider(FakeHandler handler, string usagePath, string privacyMode, out JsonObject settings, RuntimeReasoningSettings? runtimeReasoningSettings, IPrivacyAuditSink? privacyAuditSink, out ApiProviderCatalog apiProviderCatalog)
    {
        settings = ArtasConfigValidator.CreateDefaults();
        settings["privacy_mode"] = JsonValue.Create(privacyMode);
        var privacy = new PrivacyGateway(privacyMode, 12000, new PrivacyCustomRules(true, true, true, true, true), privacyAuditSink);
        apiProviderCatalog = new ApiProviderCatalog(settings, null, new MemorySecureCredentialStore());
        return new DeepSeekReasoningProvider(new HttpClient(handler), privacy, new ProviderUsageTracker(usagePath), new StaticCredentialProvider(), settings, runtimeReasoningSettings, apiProviderCatalog);
    }

    private static string RequestModel(HttpRequestMessage request)
    {
        var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        return JsonNode.Parse(body)!["model"]!.GetValue<string>();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StaticCredentialProvider : IDeepSeekCredentialProvider
    {
        public bool TryGetApiKey(out string apiKey)
        {
            apiKey = "test-key";
            return true;
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(CloneRequest(request));
            return Task.FromResult(respond(request));
        }

        private static HttpRequestMessage CloneRequest(HttpRequestMessage request)
        {
            var clone = new HttpRequestMessage(request.Method, request.RequestUri);
            if (request.Headers.Authorization is not null)
            {
                clone.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(request.Headers.Authorization.Scheme, request.Headers.Authorization.Parameter);
            }

            clone.Content = request.Content is null ? null : new StringContent(request.Content.ReadAsStringAsync().GetAwaiter().GetResult(), Encoding.UTF8, "application/json");
            return clone;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
