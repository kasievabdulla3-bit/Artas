using System.Collections.Concurrent;
using System.Text.Json;
using Artas.AI.Contracts;
using Artas.AI.Providers;
using Artas.Engine;
using Artas.Core.Configuration;
using Artas.Core.Security;

namespace Artas.UI.Tests;

public sealed class DesktopApiProviderBridgeTests
{
    [Fact]
    public async Task ProviderBridgeUpsertsSelectsAndNeverExposesSecret()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new MemoryStore());
        var bridge = new DesktopApiProviderBridge(catalog);
        var upsert = JsonDocument.Parse("""{"id":"openai","displayName":"OpenAI","endpoint":"https://api.openai.com/v1/chat/completions","model":"gpt-4.1-mini","inputCostPerMillion":0.4,"outputCostPerMillion":1.6,"timeoutSeconds":90,"key":"sk-test-33333333333333333333","persist":true}""");
        await bridge.UpsertAsync(upsert.RootElement);
        var select = JsonDocument.Parse("""{"id":"openai"}""");
        await bridge.SelectAsync(select.RootElement);

        var listed = JsonSerializer.Serialize(bridge.List(), JsonSerializerOptions.Web);

        Assert.Contains("https://api.openai.com/v1/chat/completions", listed);
        Assert.Contains("selectedProviderId\":\"openai", listed);
        Assert.Contains("hasCredential\":true", listed);
        Assert.DoesNotContain("sk-test-33333333333333333333", listed);
        Assert.Contains("credentialValue\":null", listed);
    }

    [Fact]
    public async Task ProviderBridgeRejectsPlaintextEndpointBeforeMutation()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new MemoryStore());
        var bridge = new DesktopApiProviderBridge(catalog);
        var upsert = JsonDocument.Parse("""{"id":"bad","displayName":"Bad","endpoint":"http://example.com/chat/completions","model":"x"}""");

        await Assert.ThrowsAsync<ArgumentException>(() => bridge.UpsertAsync(upsert.RootElement));
        Assert.Empty(catalog.List().Where(provider => provider.Definition.Id == "bad"));
    }

    [Fact]
    public async Task ConnectivityProbeRequiresExplicitConfirmationAndUsesSelectedApiDirectly()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new MemoryStore());
        var probe = new FakeProbe();
        var bridge = new DesktopApiProviderBridge(catalog, probe);
        var unconfirmed = JsonDocument.Parse("""{}""");
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.TestAsync(unconfirmed.RootElement));
        Assert.Equal(0, probe.Calls);

        var confirmed = JsonDocument.Parse("""{"confirmed":true}""");
        var result = JsonSerializer.Serialize(await bridge.TestAsync(confirmed.RootElement), JsonSerializerOptions.Web);
        Assert.Equal(1, probe.Calls);
        Assert.False(probe.LastRequest!.LocalFallbackAllowed);
        Assert.Contains("test-model", result);
    }

    private sealed class FakeProbe : IReasoningProvider
    {
        public int Calls;
        public ReasoningRequest? LastRequest;
        public ReasoningMode Mode => ReasoningMode.Api;
        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(new ReasoningResponse("ok", ReasoningMode.Api, "test-model", true, TotalTokens: 2));
        }
    }

    internal sealed class MemoryStore : ISecureCredentialStore
    {
        private readonly ConcurrentDictionary<string, string> values = new(StringComparer.Ordinal);
        public string BackendName => "memory-test";
        public bool IsAvailable => true;
        public ISecureCredentialStore.ReadResult Read(string key) => values.TryGetValue(key, out var value) ? ISecureCredentialStore.ReadResult.Found(value) : ISecureCredentialStore.ReadResult.NotFound();
        public bool TryWrite(string key, string value, out string failure)
        {
            values[key] = value;
            failure = string.Empty;
            return true;
        }
        public bool TryDelete(string key, out string failure)
        {
            values.TryRemove(key, out _);
            failure = string.Empty;
            return true;
        }
    }
}
