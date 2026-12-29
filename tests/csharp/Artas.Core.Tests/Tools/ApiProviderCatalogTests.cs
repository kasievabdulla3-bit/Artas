using System.Text.Json.Nodes;
using Artas.AI.Providers;
using Artas.Core.Configuration;
using Artas.Core.Tests.Integrations;
using Artas.Infrastructure.Configuration;

namespace Artas.Core.Tests.Tools;

public sealed class ApiProviderCatalogTests
{
    [Fact]
    public async Task CustomProviderPersistsMetadataButKeyStaysInSecureStore()
    {
        var directory = Path.Combine(Path.GetTempPath(), "artas-provider-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var configPath = Path.Combine(directory, "config.json");
            var store = new ArtasConfigStore(configPath);
            var secure = new MemorySecureCredentialStore();
            var settings = ArtasConfigValidator.CreateDefaults();
            using var catalog = new ApiProviderCatalog(settings, store, secure);
            var definition = Definition();
            var status = await catalog.UpsertAsync(definition, CancellationToken.None);
            Assert.False(status.HasCredential);

            status = await catalog.SetKeyAsync(definition.Id, "sk-test-33333333333333333333", persist: true, CancellationToken.None);
            Assert.True(status.HasCredential);
            Assert.Equal("memory-test", status.CredentialStorage);

            var persisted = JsonNode.Parse(await File.ReadAllTextAsync(configPath))!.AsObject();
            Assert.DoesNotContain("sk-test", persisted.ToJsonString());
            Assert.Equal(definition.Endpoint, persisted["api_providers"]![0]!["endpoint"]!.GetValue<string>());

            await catalog.SelectAsync(definition.Id, CancellationToken.None);
            using var reloaded = new ApiProviderCatalog((JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(configPath))!, store, secure);
            var selected = reloaded.SelectedDefinition();
            Assert.Equal(definition.Id, selected.Id);
            Assert.True(reloaded.TryGetKey(selected, out var key));
            Assert.Equal("sk-test-33333333333333333333", key);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task InvalidEndpointAndSelectedDeletionAreFailClosed()
    {
        var settings = ArtasConfigValidator.CreateDefaults();
        using var catalog = new ApiProviderCatalog(settings, null, new MemorySecureCredentialStore());
        Assert.Throws<ArgumentException>(() => (Definition() with { Endpoint = "http://api.example.com/chat/completions" }).Validate());
        Assert.Throws<ArgumentException>(() => (Definition() with { Endpoint = "https://api.example.com/v1/chat/completions?x=1" }).Validate());
        await catalog.UpsertAsync(Definition(), CancellationToken.None);
        await catalog.SelectAsync("openai", CancellationToken.None);
        Assert.Equal("openai", catalog.SelectedDefinition().Id);
        await catalog.DeleteAsync("openai", CancellationToken.None);
        Assert.Equal("deepseek", catalog.SelectedDefinition().Id);
    }

    [Fact]
    public async Task EndpointChangeInvalidatesStoredCredentialBeforeMutation()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new MemorySecureCredentialStore());
        await catalog.UpsertAsync(Definition(), CancellationToken.None);
        await catalog.SetKeyAsync("openai", "sk-test-33333333333333333333", persist: true, CancellationToken.None);
        Assert.True(catalog.TryGetKey(catalog.RequireCustomProvider("openai"), out _));

        var updated = await catalog.UpsertAsync(Definition() with { Endpoint = "https://api.example.com/v1/chat/completions" }, CancellationToken.None);

        Assert.False(updated.HasCredential);
        Assert.False(catalog.TryGetKey(catalog.RequireCustomProvider("openai"), out _));
    }

    [Fact]
    public async Task DisabledSelectedProviderFailsInsteadOfSilentProviderSubstitution()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new MemorySecureCredentialStore());
        await catalog.UpsertAsync(Definition(), CancellationToken.None);
        await catalog.SelectAsync("openai", CancellationToken.None);
        await catalog.UpsertAsync(Definition() with { Enabled = false }, CancellationToken.None);

        var error = Assert.Throws<Artas.Core.Errors.ArtasException>(() => catalog.SelectedDefinition());
        Assert.Equal(Artas.Core.Errors.ArtasErrorCode.CapabilityUnavailable, error.Code);
    }

    [Fact]
    public async Task ManualChatProviderRequiresExplicitOperatorRoutingOptIn()
    {
        using var catalog = new ApiProviderCatalog(ArtasConfigValidator.CreateDefaults(), null, new MemorySecureCredentialStore());
        await catalog.UpsertAsync(Definition() with { OperatorRoutingAllowed = false }, CancellationToken.None);

        var error = await Assert.ThrowsAsync<Artas.Core.Errors.ArtasException>(() => catalog.SelectAsync("openai", CancellationToken.None));
        Assert.Contains("operator routing", error.UserMessage, StringComparison.OrdinalIgnoreCase);
    }

    private static OpenAiCompatibleProviderDefinition Definition() => new(
        "openai",
        "OpenAI",
        "https://api.openai.com/v1/chat/completions",
        "gpt-4.1-mini",
        0.4m,
        1.6m,
        90,
        true);
}
