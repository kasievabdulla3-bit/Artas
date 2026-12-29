using System.Text.Json;
using Artas.AI.Contracts;
using Artas.AI.Providers;

namespace Artas.Engine;

internal sealed class DesktopApiProviderBridge(ApiProviderCatalog? catalog, IReasoningProvider? selectedApiProbe = null)
{
    public object Capability() => new
    {
        available = catalog is not null,
        openAiCompatibleChatCompletions = true,
        exactHttpsEndpointsOnly = true,
        maxProviders = ApiProviderCatalog.MaxProviders,
        credentialsInPlaintextConfig = false,
        providerMetadataPersists = catalog?.CanPersist == true,
        osSecureStorePersistentCredentials = true,
        credentialInvalidatedOnEndpointChange = true,
        sessionOnlyCredentials = true,
        selectedProviderAppliesToOperatorApiRouting = catalog is not null,
        explicitConnectivityProbe = selectedApiProbe is not null,
        deepSeekUsesExistingCredentialManager = true,
        providerCostRatesUserConfigured = true,
        directChatUsesSameCatalog = true,
        directChatEntriesWithoutCredentialsHiddenFromPicker = true,
        directChatUsageLedgerAndSpendingGuardIntegration = true,
        directChatMaxOutputTokens = 2048,
        directChatUsageFallbackIsLocalEstimateWhenProviderOmitsUsage = true,
        directChatAddedProvidersRequireExplicitOperatorRoutingOptIn = true,
        unknownProviderPricingNotInvented = true,
        automaticProviderDiscovery = false,
        arbitraryHeadersOrOAuthFlows = false,
    };

    public static object Presets() => new object[]
    {
        new { id = "openai", displayName = "OpenAI", endpoint = "https://api.openai.com/v1/chat/completions" },
        new { id = "openrouter", displayName = "OpenRouter", endpoint = "https://openrouter.ai/api/v1/chat/completions" },
        new { id = "groq", displayName = "Groq", endpoint = "https://api.groq.com/openai/v1/chat/completions" },
        new { id = "xai", displayName = "xAI", endpoint = "https://api.x.ai/v1/chat/completions" },
    };

    public object List()
    {
        Require();
        return new
        {
            selectedProviderId = catalog!.SelectedProviderId,
            providers = catalog.List().Select(ToJson).ToArray(),
        };
    }

    public async Task<object> UpsertAsync(JsonElement data)
    {
        Require();
        var definition = new OpenAiCompatibleProviderDefinition(
            RequiredText(data, "id"),
            RequiredText(data, "displayName"),
            RequiredText(data, "endpoint"),
            RequiredText(data, "model"),
            DecimalValue(data, "inputCostPerMillion", 0m),
            DecimalValue(data, "outputCostPerMillion", 0m),
            IntValue(data, "timeoutSeconds", 90),
            !data.TryGetProperty("enabled", out var enabled) || enabled.GetBoolean(),
            !data.TryGetProperty("operatorRoutingAllowed", out var operatorRoutingAllowed) || operatorRoutingAllowed.GetBoolean());
        var status = await catalog!.UpsertAsync(definition, CancellationToken.None).ConfigureAwait(true);
        if (data.TryGetProperty("key", out var keyNode) && keyNode.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(keyNode.GetString()))
        {
            var persist = !data.TryGetProperty("persist", out var persistNode) || persistNode.GetBoolean();
            status = await catalog.SetKeyAsync(definition.Id, keyNode.GetString(), persist, CancellationToken.None).ConfigureAwait(true);
        }

        return new { saved = true, provider = ToJson(status) };
    }

    public async Task<object> DeleteAsync(JsonElement data)
    {
        Require();
        await catalog!.DeleteAsync(RequiredText(data, "id"), CancellationToken.None).ConfigureAwait(true);
        return new { deleted = true, selectedProviderId = catalog.SelectedProviderId };
    }

    public async Task<object> SelectAsync(JsonElement data)
    {
        Require();
        var id = RequiredText(data, "id");
        await catalog!.SelectAsync(id, CancellationToken.None).ConfigureAwait(true);
        return new { selected = true, selectedProviderId = catalog.SelectedProviderId };
    }

    public async Task<object> SetKeyAsync(JsonElement data)
    {
        Require();
        var persist = !data.TryGetProperty("persist", out var persistNode) || persistNode.GetBoolean();
        var status = await catalog!.SetKeyAsync(RequiredText(data, "id"), RequiredText(data, "key"), persist, CancellationToken.None).ConfigureAwait(true);
        return new { saved = true, persisted = persist, provider = ToJson(status) };
    }

    public async Task<object> ClearKeyAsync(JsonElement data)
    {
        Require();
        var status = await catalog!.ClearKeyAsync(RequiredText(data, "id"), CancellationToken.None).ConfigureAwait(true);
        return new { cleared = true, provider = ToJson(status) };
    }

    public async Task<object> TestAsync(JsonElement data)
    {
        Require();
        if (selectedApiProbe is null)
        {
            throw new InvalidOperationException("API connectivity probe is unavailable.");
        }

        if (!data.TryGetProperty("confirmed", out var confirmed) || confirmed.ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException("Тест API отправляет маленький внешний запрос и может стоить tokens; повторите с confirmed=true.");
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var response = await selectedApiProbe.CompleteAsync(new ReasoningRequest(
            "Connectivity probe. Answer exactly: ok",
            ReasoningMode.Api,
            ThinkingEnabled: false,
            PrivacySensitive: false,
            MaxTokens: 32,
            LocalFallbackAllowed: false,
            CloudFallbackAllowed: false), CancellationToken.None).ConfigureAwait(true);
        return new
        {
            ok = true,
            response.ModelId,
            response.TotalTokens,
            response.EstimatedCostUsd,
            elapsedMilliseconds = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            selectedProviderId = catalog!.SelectedProviderId,
        };
    }

    private static object ToJson(ApiProviderStatus status) => new
    {
        status.Definition.Id,
        status.Definition.DisplayName,
        status.Definition.Endpoint,
        status.Definition.Model,
        status.Definition.InputCostPerMillion,
        status.Definition.OutputCostPerMillion,
        status.Definition.TimeoutSeconds,
        status.Definition.Enabled,
        status.Definition.OperatorRoutingAllowed,
        status.Selected,
        status.HasCredential,
        status.CredentialStorage,
        credentialValue = (string?)null,
    };

    private void Require()
    {
        if (catalog is null)
        {
            throw new InvalidOperationException("API provider catalog is unavailable.");
        }
    }

    private static string RequiredText(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var node) || node.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(node.GetString()))
        {
            throw new InvalidOperationException("Missing required string field " + name + ".");
        }

        return node.GetString()!.Trim();
    }

    private static decimal DecimalValue(JsonElement data, string name, decimal fallback)
    {
        if (!data.TryGetProperty(name, out var node))
        {
            return fallback;
        }

        if (node.ValueKind != JsonValueKind.Number || !node.TryGetDecimal(out var value) || value < 0)
        {
            throw new InvalidOperationException("Invalid non-negative numeric field " + name + ".");
        }

        return value;
    }

    private static int IntValue(JsonElement data, string name, int fallback)
    {
        if (!data.TryGetProperty(name, out var node))
        {
            return fallback;
        }

        if (node.ValueKind != JsonValueKind.Number || !node.TryGetInt32(out var value))
        {
            throw new InvalidOperationException("Invalid integer field " + name + ".");
        }

        return value;
    }
}
