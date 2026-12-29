using Artas.Core.Security;

namespace Artas.AI.DeepSeek;

public sealed class SessionDeepSeekCredentialProvider : IDeepSeekCredentialProvider
{
    private const string PersistentKeyName = "deepseek_api_key";
    private readonly object _gate = new();
    private string _environmentApiKey;
    private readonly ISecureCredentialStore? _secureCredentialStore;
    private string? _sessionApiKey;
    private string _persistentStoreDiagnostic = string.Empty;
    private ISecureCredentialStore.ReadStatus? _persistentReadStatus;

    public SessionDeepSeekCredentialProvider(ISecureCredentialStore? secureCredentialStore = null)
    {
        _secureCredentialStore = secureCredentialStore;
        _environmentApiKey = Environment.GetEnvironmentVariable(EnvironmentDeepSeekCredentialProvider.EnvironmentVariableName)?.Trim() ?? string.Empty;
        if (_environmentApiKey.Length != 0)
        {
            Environment.SetEnvironmentVariable(EnvironmentDeepSeekCredentialProvider.EnvironmentVariableName, null);
        }
    }

    public string Source
    {
        get
        {
            string? sessionKey;
            string environmentKey;
            lock (_gate)
            {
                sessionKey = _sessionApiKey;
                environmentKey = _environmentApiKey;
            }

            if (sessionKey is not null)
            {
                return "session";
            }

            if (environmentKey.Length != 0)
            {
                return "environment";
            }

            if (_secureCredentialStore is null)
            {
                return "missing";
            }

            ISecureCredentialStore.ReadStatus? observed;
            lock (_gate)
            {
                observed = _persistentReadStatus;
            }

            return observed switch
            {
                ISecureCredentialStore.ReadStatus.Found => "keychain",
                ISecureCredentialStore.ReadStatus.NotFound => "missing",
                ISecureCredentialStore.ReadStatus.Unavailable => "keychain-unavailable",
                ISecureCredentialStore.ReadStatus.Error => "keychain-error",
                _ => _secureCredentialStore.IsAvailable ? "keychain-unverified" : "keychain-unavailable",
            };
        }
    }

    public string PersistentStoreBackendName => _secureCredentialStore?.BackendName ?? "none";

    public bool PersistentStoreAvailable => _secureCredentialStore?.IsAvailable == true;

    public string PersistentStoreDiagnostic
    {
        get
        {
            lock (_gate)
            {
                return _persistentStoreDiagnostic;
            }
        }
    }

    public bool TryGetApiKey(out string apiKey)
    {
        lock (_gate)
        {
            apiKey = _sessionApiKey ?? _environmentApiKey;
            if (apiKey.Length != 0)
            {
                return true;
            }
        }

        var persistent = ReadPersistent();
        if (persistent.Status == ISecureCredentialStore.ReadStatus.Found && persistent.Value is { Length: > 0 } value)
        {
            apiKey = value;
            return true;
        }

        apiKey = string.Empty;
        return false;
    }

    public bool TrySetSessionApiKey(string? candidate, out string error)
    {
        if (!TryValidateApiKey(candidate, out var key, out error))
        {
            return false;
        }

        lock (_gate)
        {
            _sessionApiKey = key;
        }

        error = string.Empty;
        return true;
    }

    public bool TrySetPersistentApiKey(string? candidate, out string error)
    {
        if (!TryValidateApiKey(candidate, out var key, out error))
        {
            return false;
        }

        if (_secureCredentialStore is null || !_secureCredentialStore.IsAvailable)
        {
            error = "Безопасное системное хранилище ключей недоступно; ключ не сохранён в обычный конфиг.";
            SetPersistentDiagnostic(error);
            return false;
        }

        if (!_secureCredentialStore.TryWrite(PersistentKeyName, key, out error))
        {
            SetPersistentDiagnostic(error);
            return false;
        }

        lock (_gate)
        {
            _sessionApiKey = null;
        }

        lock (_gate)
        {
            _persistentReadStatus = ISecureCredentialStore.ReadStatus.Found;
            _persistentStoreDiagnostic = string.Empty;
        }

        error = string.Empty;
        return true;
    }

    public void ClearSessionApiKey()
    {
        lock (_gate)
        {
            _sessionApiKey = null;
        }
    }

    public void ClearInMemoryApiKeys()
    {
        lock (_gate)
        {
            _sessionApiKey = null;
            _environmentApiKey = string.Empty;
        }
    }

    public bool TryClearPersistentApiKey(out string error)
    {
        if (_secureCredentialStore is null || !_secureCredentialStore.IsAvailable)
        {
            error = "Безопасное системное хранилище ключей недоступно; постоянный ключ не мог быть проверен или удалён.";
            SetPersistentDiagnostic(error);
            return false;
        }

        if (!_secureCredentialStore.TryDelete(PersistentKeyName, out error))
        {
            SetPersistentDiagnostic(error);
            return false;
        }

        lock (_gate)
        {
            _persistentReadStatus = ISecureCredentialStore.ReadStatus.NotFound;
            _persistentStoreDiagnostic = string.Empty;
        }

        error = string.Empty;
        return true;
    }

    public bool TryClearAllApiKeys(out string error)
    {
        ClearInMemoryApiKeys();
        if (!TryClearPersistentApiKey(out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    private ISecureCredentialStore.ReadResult ReadPersistent()
    {
        if (_secureCredentialStore is null)
        {
            return ISecureCredentialStore.ReadResult.NotFound();
        }

        var result = _secureCredentialStore.Read(PersistentKeyName);
        lock (_gate)
        {
            _persistentReadStatus = result.Status;
            _persistentStoreDiagnostic = result.Status is ISecureCredentialStore.ReadStatus.Found or ISecureCredentialStore.ReadStatus.NotFound ? string.Empty : result.Error;
        }

        return result;
    }

    private void SetPersistentDiagnostic(string diagnostic)
    {
        lock (_gate)
        {
            _persistentStoreDiagnostic = diagnostic;
        }
    }

    private static bool TryValidateApiKey(string? candidate, out string key, out string error)
    {
        key = candidate?.Trim() ?? string.Empty;
        if (key.Length < 20 || key.Length > 200 || key.Any(char.IsControl) || key.Any(char.IsWhiteSpace))
        {
            error = "Ключ выглядит некорректно: он должен быть одной строкой длиной 20–200 символов без пробелов.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
