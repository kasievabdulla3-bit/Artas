using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.AI.Contracts;
using Artas.AI.Usage;
using Artas.Core.Errors;
using Artas.Core.Models;
using Artas.Core.Privacy;
using Artas.AI.Providers;

namespace Artas.AI.DeepSeek;

public sealed class DeepSeekReasoningProvider : IReasoningProvider
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private static readonly TimeSpan[] RetryBackoffs =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(6),
        TimeSpan.FromSeconds(8),
    ];

    private readonly HttpClient _httpClient;
    private readonly PrivacyGateway _privacyGateway;
    private readonly ProviderUsageTracker _usageTracker;
    private readonly IDeepSeekCredentialProvider _credentialProvider;
    private readonly JsonObject _settings;
    private readonly RuntimeReasoningSettings? _runtimeReasoningSettings;
    private readonly ApiProviderCatalog? _apiProviderCatalog;

    public DeepSeekReasoningProvider(
        HttpClient httpClient,
        PrivacyGateway privacyGateway,
        ProviderUsageTracker usageTracker,
        IDeepSeekCredentialProvider credentialProvider,
        JsonObject settings,
        RuntimeReasoningSettings? runtimeReasoningSettings = null,
        ApiProviderCatalog? apiProviderCatalog = null)
    {
        _httpClient = httpClient;
        _privacyGateway = privacyGateway;
        _usageTracker = usageTracker;
        _credentialProvider = credentialProvider;
        _settings = settings;
        _runtimeReasoningSettings = runtimeReasoningSettings;
        _apiProviderCatalog = apiProviderCatalog;
    }

    public ReasoningMode Mode => ReasoningMode.Api;

    public async Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Пустой запрос не отправляется внешнему AI-провайдеру.");
        }

        if (request.ResponseJsonSchema?.Length > 12000)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Structured output schema превышает безопасный лимит 12000 символов; запрос не отправляется внешнему AI-провайдеру.");
        }

        var reasoningSnapshot = _runtimeReasoningSettings?.Snapshot;
        var deepSeekEnabled = reasoningSnapshot?.DeepSeekEnabled ?? ReadBoolean("deepseek_enabled", fallback: true);
        var provider = _apiProviderCatalog?.SelectedDefinition() ?? DeepSeekDefinition(reasoningSnapshot?.DeepSeekModel ?? ReadString("deepseek_model", RuntimeReasoningSettings.DeepSeekChatModel));
        var providerLabel = provider.DisplayName;
        if (!deepSeekEnabled)
        {
            throw new ArtasException(ArtasErrorCode.PrivacyBlocked, "Внешний API выключен в настройках.");
        }

        string apiKey;
        if (string.Equals(provider.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal))
        {
            if (!_credentialProvider.TryGetApiKey(out apiKey!))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, $"DeepSeek API key не найден или системное хранилище недоступно. Сохраните ключ в настройках Artas либо установите переменную окружения {EnvironmentDeepSeekCredentialProvider.EnvironmentVariableName}; ключ не сохраняется в обычной конфигурации.");
            }
        }
        else if (_apiProviderCatalog is null || !_apiProviderCatalog.TryGetKey(provider, out apiKey!))
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "API key для " + providerLabel + " не найден или системное хранилище недоступно; ключ не сохраняется в обычной конфигурации.");
        }

        var model = string.Equals(provider.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal)
            ? reasoningSnapshot?.DeepSeekModel ?? ReadString("deepseek_model", RuntimeReasoningSettings.DeepSeekChatModel)
            : provider.Model;
        var inputRate = provider.InputCostPerMillion;
        var outputRate = provider.OutputCostPerMillion;
        var estimatedPromptTokens = Math.Max(1, request.Prompt.Length / 4);
        CheckLimits(provider, estimatedPromptTokens, request.MaxTokens, inputRate, outputRate);

        var timeoutSeconds = provider.TimeoutSeconds;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var prepared = _privacyGateway.InspectOutbound(request.Prompt, provider.Id, "chat", containsFileContext: request.PrivacySensitive, containsMemoryContext: request.ContainsMemoryContext, correlationId: request.CorrelationId);
        if (prepared.Text is null)
        {
            throw new ArtasException(ArtasErrorCode.PrivacyBlocked, prepared.Decision.Reason);
        }

        Exception? lastTransient = null;
        for (var attempt = 0; attempt <= RetryBackoffs.Length; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt != 0)
            {
                try
                {
                    await Task.Delay(RetryBackoffs[attempt - 1], deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, providerLabel + " не ответил за отведённый timeout. Проверьте сеть или timeout выбранного провайдера.", technicalDetails: null, innerException: lastTransient);
                }
            }

            try
            {
                var response = await SendOnceAsync(provider, providerLabel, apiKey, model, prepared.Text, request.MaxTokens, !string.IsNullOrWhiteSpace(request.ResponseJsonSchema), deadline.Token).ConfigureAwait(false);
                RecordUsage(provider.Id, model, response.PromptTokens, response.CompletionTokens, response.TotalTokens, inputRate, outputRate);
                return response with { PrivacyRedactions = prepared.Decision.Redactions, PrivacyMinimized = prepared.Decision.Minimized == true };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                lastTransient = ex;
                if (attempt == RetryBackoffs.Length || deadline.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        if (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, providerLabel + " не ответил за отведённый timeout. Проверьте сеть или timeout выбранного провайдера.", technicalDetails: null, innerException: lastTransient);
        }

        throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, providerLabel + " временно недоступен после bounded retry; локальная модель не была использована скрытно.", technicalDetails: null, innerException: lastTransient);
    }

    private async Task<ReasoningResponse> SendOnceAsync(OpenAiCompatibleProviderDefinition provider, string providerLabel, string apiKey, string model, string prompt, int maxTokens, bool useJsonObjectResponse, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, provider.Endpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var messages = new JsonArray();
        if (useJsonObjectResponse)
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = "You are a strict JSON generator. Return only one valid JSON object matching the requested schema. Do not use markdown or explanations.",
            });
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages,
            ["max_tokens"] = Math.Clamp(maxTokens, 64, 8192),
            ["stream"] = false,
        };
        if (useJsonObjectResponse)
        {
            payload["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        message.Content = JsonContent.Create(payload);

        using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if ((response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500) && response.StatusCode != HttpStatusCode.NotImplemented)
        {
            throw new HttpRequestException($"transient provider status {(int)response.StatusCode}", null, response.StatusCode);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, providerLabel + " вернул HTTP " + (int)response.StatusCode + "; запрос не был отправлен локальной модели.");
        }

        var bytes = await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false);

        JsonObject root;
        try
        {
            root = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("provider response root is not an object");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, providerLabel + " вернул некорректный JSON; скрытый локальный fallback не выполнялся.", technicalDetails: null, innerException: ex);
        }

        var choice = root["choices"] is JsonArray choices && choices.Count != 0 && choices[0] is JsonObject first ? first : null;
        var text = Artas.AI.AssistantContent.Read(choice?["message"]);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, providerLabel + " вернул пустой или структурно неожиданный ответ.");
        }

        var usage = root["usage"] as JsonObject;
        var promptTokens = ReadUsageInt(usage, "prompt_tokens");
        var completionTokens = ReadUsageInt(usage, "completion_tokens");
        var totalTokens = usage is not null && usage["total_tokens"] is not null ? ReadUsageInt(usage, "total_tokens") : promptTokens + completionTokens;
        return new ReasoningResponse(
            text.Trim(),
            ReasoningMode.Api,
            model,
            true,
            promptTokens,
            completionTokens,
            totalTokens,
            decimal.Round(promptTokens / 1_000_000m * provider.InputCostPerMillion + completionTokens / 1_000_000m * provider.OutputCostPerMillion, 6));
    }


    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream(capacity: Math.Min(MaxResponseBytes, 256 * 1024));
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return output.ToArray();
            }

            if (output.Length + read > MaxResponseBytes)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Ответ внешнего API-провайдера превышает безопасный лимит 2 MiB и был отклонён.");
            }

            output.Write(buffer, 0, read);
        }
    }

    private OpenAiCompatibleProviderDefinition DeepSeekDefinition(string model)
    {
        var input = ReadRate("deepseek_input_cost_per_million", 0.56m);
        var output = ReadRate("deepseek_output_cost_per_million", 1.68m);
        var timeout = (int)Math.Clamp(ReadDouble("deepseek_timeout", 90), 5, 300);
        return new OpenAiCompatibleProviderDefinition(
            OpenAiCompatibleProviderDefinition.DeepSeekId,
            "DeepSeek",
            "https://api.deepseek.com/chat/completions",
            model,
            input,
            output,
            timeout,
            true);
    }

    private void CheckLimits(OpenAiCompatibleProviderDefinition provider, int estimatedPromptTokens, int maxTokens, decimal inputRate, decimal outputRate)
    {
        var usage = _usageTracker.MonthUsage(provider.Id);
        var tokenLimit = ReadNonNegativeLong(string.Equals(provider.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal) ? "deepseek_monthly_token_limit" : "api_monthly_token_limit");
        if (tokenLimit != 0 && usage.TotalTokens + estimatedPromptTokens + maxTokens >= tokenLimit)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Достигнут месячный лимит токенов выбранного API-провайдера.");
        }

        var costLimit = ReadNonNegativeDecimal(string.Equals(provider.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal) ? "deepseek_monthly_cost_limit_usd" : "api_monthly_cost_limit_usd");
        if (costLimit == 0m)
        {
            return;
        }

        var estimatedCost = estimatedPromptTokens / 1_000_000m * inputRate + maxTokens / 1_000_000m * outputRate;
        if (usage.EstimatedCostUsd + estimatedCost >= costLimit)
        {
            throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Месячный лимит расходов выбранного API-провайдера будет превышен.");
        }
    }

    private void RecordUsage(string providerId, string model, int promptTokens, int completionTokens, int totalTokens, decimal inputRate, decimal outputRate)
    {
        _usageTracker.Record(providerId, model, promptTokens, completionTokens, totalTokens, inputRate, outputRate);
    }

    private bool ReadBoolean(string key, bool fallback) =>
        _settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? node!.GetValue<bool>() : fallback;

    private string ReadString(string key, string fallback) =>
        _settings.TryGetPropertyValue(key, out var node) && node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : fallback;

    private double ReadDouble(string key, double fallback)
    {
        if (!_settings.TryGetPropertyValue(key, out var node) || node?.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<double>(out var value) || !double.IsFinite(value))
        {
            return fallback;
        }

        return value;
    }

    private decimal ReadRate(string key, decimal fallback)
    {
        if (!_settings.TryGetPropertyValue(key, out var node) || node?.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<decimal>(out var value) || value < 0m)
        {
            return fallback;
        }

        return value;
    }

    private long ReadNonNegativeLong(string key)
    {
        if (!_settings.TryGetPropertyValue(key, out var node) || node is null || node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<long>(out var value) || value < 0)
        {
            return 0;
        }

        return value;
    }

    private decimal ReadNonNegativeDecimal(string key)
    {
        if (!_settings.TryGetPropertyValue(key, out var node) || node is null || node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<decimal>(out var value) || value < 0m)
        {
            return 0m;
        }

        return value;
    }

    private static int ReadUsageInt(JsonObject? usage, string key)
    {
        if (usage is null || usage[key] is null)
        {
            return 0;
        }

        return usage[key]!.GetValueKind() == JsonValueKind.Number && usage[key]!.AsValue().TryGetValue<int>(out var value) && value >= 0 ? value : 0;
    }

    private static bool IsTransient(Exception exception) =>
        exception is HttpRequestException or IOException or TaskCanceledException or TimeoutException;
}
