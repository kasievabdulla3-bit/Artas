using System.Text.Json;
using System.Text.Json.Nodes;
using Artas.Core.Configuration;
using Artas.Core.Errors;
using Artas.Core.Security;
using Artas.AI.DeepSeek;

namespace Artas.AI.Providers;

public sealed class ApiProviderCatalog : IDisposable
{
    public const int MaxProviders = 8;
    private const string ConfigArrayKey = "api_providers";
    private const string SelectedProviderKey = "api_provider_id";
    private readonly object _gate = new();
    private readonly JsonObject _settings;
    private readonly IArtasConfigStore? _configStore;
    private readonly ISecureCredentialStore? _secureCredentialStore;
    private readonly IDeepSeekCredentialProvider? _deepSeekCredentialProvider;
    private readonly Dictionary<string, OpenAiCompatibleProviderDefinition> _providers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sessionKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deleting = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _credentialMutationLock = new(1, 1);
    private string _selectedProviderId = OpenAiCompatibleProviderDefinition.DeepSeekId;

    public ApiProviderCatalog(JsonObject settings, IArtasConfigStore? configStore = null, ISecureCredentialStore? secureCredentialStore = null, IDeepSeekCredentialProvider? deepSeekCredentialProvider = null)
    {
        _settings = settings;
        _configStore = configStore;
        _secureCredentialStore = secureCredentialStore;
        _deepSeekCredentialProvider = deepSeekCredentialProvider;
        LoadInitial(settings);
    }

    public void Dispose()
    {
        _mutationLock.Dispose();
        _credentialMutationLock.Dispose();
    }

    public bool CanPersist => _configStore is not null;

    public IReadOnlyList<ApiProviderStatus> List()
    {
        lock (_gate)
        {
            return _providers.Values.OrderBy(provider => provider.Id, StringComparer.Ordinal).Select(StatusFor).ToArray();
        }
    }

    public string SelectedProviderId
    {
        get
        {
            lock (_gate)
            {
                return _selectedProviderId;
            }
        }
    }

    public OpenAiCompatibleProviderDefinition SelectedDefinition()
    {
        lock (_gate)
        {
            if (!_providers.TryGetValue(_selectedProviderId, out var selected))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Выбранный API-провайдер больше не настроен; внешний запрос не отправлен другому провайдеру.");
            }

            if (!selected.Enabled)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Выбранный API-провайдер выключен; внешний запрос не отправлен другому провайдеру.");
            }

            if (!string.Equals(selected.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal) && !selected.OperatorRoutingAllowed)
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Этот API-провайдер пока разрешён только для ручного чата, потому что его тарифы/operator routing не настроены; автономный внешний запрос не отправлен.");
            }

            return selected;
        }
    }

    public OpenAiCompatibleProviderDefinition RequireCustomProvider(string id)
    {
        lock (_gate)
        {
            if (!_providers.TryGetValue(id, out var definition) || string.Equals(id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Неизвестный дополнительный API-провайдер.");
            }

            return definition;
        }
    }

    public async Task<ApiProviderStatus> UpsertAsync(OpenAiCompatibleProviderDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Validate();
        await _credentialMutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var endpointChanged = false;
            lock (_gate)
            {
                endpointChanged = _providers.TryGetValue(definition.Id, out var existing)
                    && !string.Equals(existing.Endpoint, definition.Endpoint, StringComparison.Ordinal);
            }

            if (endpointChanged)
            {
                // Credentials are endpoint-bound in practice: changing the target must not
                // silently send an existing bearer token to a different server.
                lock (_gate)
                {
                    _sessionKeys.Remove(definition.Id);
                }

                if (!SecureStoreAvailable(out var secureError))
                {
                    throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Endpoint не изменён: нельзя гарантированно отвязать старый ключ, потому что secure store недоступен. " + secureError);
                }

                if (!_secureCredentialStore!.TryDelete(CredentialKey(definition.Id), out var failure))
                {
                    throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Endpoint не изменён: не удалось удалить ключ старого endpoint. " + failure);
                }
            }

            await PersistMutationAsync(() =>
            {
                if (_deleting.Contains(definition.Id))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Провайдер сейчас удаляется; повторите после завершения удаления.");
                }

                if (!_providers.ContainsKey(definition.Id) && _providers.Count(provider => !string.Equals(provider.Key, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal)) >= MaxProviders)
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "Достигнут лимит дополнительных API-провайдеров.");
                }

                _providers[definition.Id] = definition;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _credentialMutationLock.Release();
        }

        lock (_gate)
        {
            return StatusFor(definition);
        }
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            RequireCustomProvider(id);
            if (!_deleting.Add(id))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Провайдер уже удаляется.");
            }
        }

        await _credentialMutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!SecureStoreAvailable(out var secureError))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Провайдер не удалён: безопасное хранилище недоступно, поэтому нельзя гарантированно удалить его ключ. " + secureError);
            }

            if (!_secureCredentialStore!.TryDelete(CredentialKey(id), out var failure))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Провайдер не удалён: не удалось удалить ключ из системного хранилища. " + failure);
            }

            await PersistMutationAsync(() =>
            {
                _providers.Remove(id);
                _sessionKeys.Remove(id);
                if (string.Equals(_selectedProviderId, id, StringComparison.Ordinal))
                {
                    _selectedProviderId = OpenAiCompatibleProviderDefinition.DeepSeekId;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _credentialMutationLock.Release();
            lock (_gate)
            {
                _deleting.Remove(id);
            }
        }
    }

    public async Task SelectAsync(string id, CancellationToken cancellationToken)
    {
        ThrowIfDeleting(id);
        lock (_gate)
        {
            if (!_providers.TryGetValue(id, out var definition))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Неизвестный API-провайдер.");
            }

            if (!definition.Enabled)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Нельзя выбрать выключенного API-провайдера.");
            }

            if (!string.Equals(id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal) && !definition.OperatorRoutingAllowed)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Нельзя выбрать для operator routing провайдера без настроенных тарифов/operator routing. Он остаётся доступен для ручного чата.");
            }
        }

        await PersistMutationAsync(() => _selectedProviderId = id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ApiProviderStatus> SetKeyAsync(string id, string? key, bool persist, CancellationToken cancellationToken)
    {
        key = ValidateKey(key);
        await _credentialMutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireCustomProvider(id);
            ThrowIfDeleting(id);
            if (persist)
            {
                if (!SecureStoreAvailable(out var secureError))
                {
                    throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "API key не сохранён: безопасное системное хранилище недоступно; ключ не записывается в обычный конфиг. " + secureError);
                }

                if (!_secureCredentialStore!.TryWrite(CredentialKey(id), key, out var failure))
                {
                    throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "API key не сохранён в системном хранилище. " + failure);
                }

                lock (_gate)
                {
                    _sessionKeys.Remove(id);
                }
            }
            else
            {
                lock (_gate)
                {
                    _sessionKeys[id] = key;
                }
            }
        }
        finally
        {
            _credentialMutationLock.Release();
        }

        await Task.CompletedTask.ConfigureAwait(false);
        lock (_gate)
        {
            return StatusFor(_providers[id]);
        }
    }

    public async Task<ApiProviderStatus> ClearKeyAsync(string id, CancellationToken cancellationToken)
    {
        await _credentialMutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireCustomProvider(id);
            ThrowIfDeleting(id);
            if (!SecureStoreAvailable(out var secureError))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Ключ не удалён: безопасное хранилище недоступно, поэтому нельзя гарантировать удаление persistent copy. " + secureError);
            }

            if (!_secureCredentialStore!.TryDelete(CredentialKey(id), out var failure))
            {
                throw new ArtasException(ArtasErrorCode.CapabilityUnavailable, "Не удалось удалить ключ из системного хранилища. " + failure);
            }

            lock (_gate)
            {
                _sessionKeys.Remove(id);
            }
        }
        finally
        {
            _credentialMutationLock.Release();
        }

        await Task.CompletedTask.ConfigureAwait(false);
        lock (_gate)
        {
            return StatusFor(_providers[id]);
        }
    }

    public bool TryGetKey(OpenAiCompatibleProviderDefinition definition, out string key)
    {
        if (string.Equals(definition.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal))
        {
            key = string.Empty;
            return false;
        }

        lock (_gate)
        {
            if (_sessionKeys.TryGetValue(definition.Id, out key!))
            {
                return true;
            }
        }

        if (_secureCredentialStore is null)
        {
            key = string.Empty;
            return false;
        }

        var result = _secureCredentialStore.Read(CredentialKey(definition.Id));
        if (result.Status == ISecureCredentialStore.ReadStatus.Found && result.Value is { Length: > 0 } stored)
        {
            key = stored;
            return true;
        }

        key = string.Empty;
        return false;
    }

    private void ThrowIfDeleting(string id)
    {
        lock (_gate)
        {
            if (_deleting.Contains(id))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Провайдер сейчас удаляется; повторите после завершения удаления.");
            }
        }
    }

    private ApiProviderStatus StatusFor(OpenAiCompatibleProviderDefinition definition)
    {
        var deepSeek = string.Equals(definition.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal);
        var hasSession = !deepSeek && _sessionKeys.ContainsKey(definition.Id);
        var persistent = false;
        var hasLegacyKey = deepSeek && _deepSeekCredentialProvider?.TryGetApiKey(out _) == true;
        string keyStorage = deepSeek
            ? hasLegacyKey ? "legacy-deepseek-credential-provider" : "missing"
            : hasSession ? "session-memory" : "missing";
        if (!string.Equals(definition.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal) && !hasSession && _secureCredentialStore is not null)
        {
            var read = _secureCredentialStore.Read(CredentialKey(definition.Id));
            persistent = read.Status == ISecureCredentialStore.ReadStatus.Found;
            keyStorage = persistent ? _secureCredentialStore.BackendName : read.Status is ISecureCredentialStore.ReadStatus.Unavailable or ISecureCredentialStore.ReadStatus.Error ? "unavailable" : "missing";
        }

        return new ApiProviderStatus(definition, string.Equals(_selectedProviderId, definition.Id, StringComparison.Ordinal), hasLegacyKey || hasSession || persistent, keyStorage);
    }

    private readonly SemaphoreSlim _mutationLock = new(1, 1);

    private async Task PersistMutationAsync(Action mutation, CancellationToken cancellationToken)
    {
        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, OpenAiCompatibleProviderDefinition> beforeProviders;
        string beforeSelected;
        try
        {
            lock (_gate)
            {
                beforeProviders = new Dictionary<string, OpenAiCompatibleProviderDefinition>(_providers, StringComparer.Ordinal);
                beforeSelected = _selectedProviderId;
                mutation();
            }

            var array = new JsonArray();
            string selected;
            lock (_gate)
            {
                foreach (var definition in _providers.Values.Where(provider => !string.Equals(provider.Id, OpenAiCompatibleProviderDefinition.DeepSeekId, StringComparison.Ordinal)).OrderBy(provider => provider.Id, StringComparer.Ordinal))
                {
                    array.Add(definition.ToJson());
                }

                selected = _selectedProviderId;
            }

            if (_configStore is not null)
            {
                try
                {
                    await _configStore.SavePatchAsync(new Dictionary<string, JsonNode?>
                    {
                        [ConfigArrayKey] = array,
                        [SelectedProviderKey] = JsonValue.Create(selected),
                    }, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    lock (_gate)
                    {
                        _providers.Clear();
                        foreach (var (id, definition) in beforeProviders)
                        {
                            _providers[id] = definition;
                        }

                        _selectedProviderId = beforeSelected;
                    }

                    throw;
                }
            }
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    private void LoadInitial(JsonObject settings)
    {
        lock (_gate)
        {
            _providers.Clear();
            _providers[OpenAiCompatibleProviderDefinition.DeepSeekId] = DeepSeekFallbackDefinition();
            if (settings[ConfigArrayKey] is JsonArray array && array.Count <= MaxProviders)
            {
                foreach (var item in array)
                {
                    if (item is JsonObject json)
                    {
                        try
                        {
                            var definition = OpenAiCompatibleProviderDefinition.FromJson(json);
                            if (!_providers.ContainsKey(definition.Id))
                            {
                                _providers[definition.Id] = definition;
                            }
                        }
                        catch (ArgumentException)
                        {
                            // Invalid external provider entries are ignored fail-closed; they are never used.
                        }
                    }
                }
            }

            _selectedProviderId = settings[SelectedProviderKey]?.GetValueKind() == JsonValueKind.String
                ? settings[SelectedProviderKey]!.GetValue<string>()
                : OpenAiCompatibleProviderDefinition.DeepSeekId;
        }
    }

    private OpenAiCompatibleProviderDefinition DeepSeekFallbackDefinition()
    {
        var model = _settings["deepseek_model"]?.GetValueKind() == JsonValueKind.String ? _settings["deepseek_model"]!.GetValue<string>() : "deepseek-chat";
        var timeout = ReadNumber(_settings, "deepseek_timeout", 90);
        var input = ReadNumber(_settings, "deepseek_input_cost_per_million", 0.56m);
        var output = ReadNumber(_settings, "deepseek_output_cost_per_million", 1.68m);
        return new OpenAiCompatibleProviderDefinition(
            OpenAiCompatibleProviderDefinition.DeepSeekId,
            "DeepSeek",
            "https://api.deepseek.com/chat/completions",
            model,
            input,
            output,
            (int)Math.Clamp(timeout, 5, 300),
            true);
    }

    private static decimal ReadNumber(JsonObject settings, string key, decimal fallback) =>
        settings[key]?.GetValueKind() == JsonValueKind.Number && settings[key]!.AsValue().TryGetValue<decimal>(out var value) && value >= 0 ? value : fallback;

    private static string ValidateKey(string? key)
    {
        key = key?.Trim() ?? string.Empty;
        if (key.Length is < 20 or > 4096 || key.Any(char.IsControl) || key.Any(char.IsWhiteSpace))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "API key должен быть одной строкой длиной 20–4096 символов без пробелов и control characters.");
        }

        return key;
    }

    private bool SecureStoreAvailable(out string error)
    {
        if (_secureCredentialStore?.IsAvailable == true)
        {
            error = string.Empty;
            return true;
        }

        error = _secureCredentialStore?.BackendName ?? "secure store unavailable";
        return false;
    }

    private static string CredentialKey(string id) => "api_provider_" + id + "_api_key";
}

public sealed record ApiProviderStatus(OpenAiCompatibleProviderDefinition Definition, bool Selected, bool HasCredential, string CredentialStorage);
