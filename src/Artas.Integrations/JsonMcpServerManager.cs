using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Artas.Core.Integrations;
using Artas.Core.Security;
using Artas.Integrations.Contracts;

namespace Artas.Integrations;

public sealed partial class JsonMcpServerManager(string storePath, ISecureCredentialStore? credentialStore = null) : IMcpServerManager, IDisposable
{
    private const int MaxServers = 64;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, CachedMcpConnection> _connections = new(StringComparer.Ordinal);
    private readonly string _discoveryCachePath = DeriveDiscoveryCachePath(storePath);
    private readonly SemaphoreSlim _discoveryGate = new(1, 1);
    private Dictionary<string, CachedDiscoveryEntry>? _discoveryCache;

    public void Dispose()
    {
        foreach (var pair in _connections)
        {
            if (_connections.TryRemove(pair.Key, out var connection))
            {
                connection.RetireWhenIdle();
            }
        }

        _gate.Dispose();
    }

    public async Task<IReadOnlyList<McpServerDefinition>> ListAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(McpServerDefinition server, CancellationToken cancellationToken)
    {
        var normalized = NormalizeAndValidate(server);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var servers = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var index = servers.FindIndex(existing => string.Equals(existing.Id, normalized.Id, StringComparison.Ordinal));
            if (index < 0 && servers.Count >= MaxServers)
            {
                throw new InvalidOperationException("MCP server catalog is limited to " + MaxServers + " explicit entries.");
            }

            if (index < 0)
            {
                servers.Add(normalized);
            }
            else
            {
                servers[index] = normalized;
            }

            await SaveUnsafeAsync(servers, cancellationToken).ConfigureAwait(false);
            InvalidateConnections(normalized.Id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var servers = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var removed = servers.RemoveAll(server => string.Equals(server.Id, id, StringComparison.Ordinal)) != 0;
            if (removed)
            {
                await SaveUnsafeAsync(servers, cancellationToken).ConfigureAwait(false);
                credentialStore?.TryDelete(CredentialKey(id), out _);
                InvalidateConnections(id);
            }

            return removed;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<McpServerDefinition?> SetEnabledAsync(string id, bool enabled, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var servers = (await LoadUnsafeAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var index = servers.FindIndex(server => string.Equals(server.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                return null;
            }

            servers[index] = servers[index] with { Enabled = enabled };
            await SaveUnsafeAsync(servers, cancellationToken).ConfigureAwait(false);
            InvalidateConnections(id);
            return servers[index];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<McpServerConnectionTestResult> TestConnectionAsync(string id, CancellationToken cancellationToken)
    {
        var server = (await ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (server is null)
        {
            return new McpServerConnectionTestResult(false, 0, "MCP server not found.");
        }

        if (!server.Enabled)
        {
            return new McpServerConnectionTestResult(false, 0, "MCP server is disabled.");
        }

        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bounded.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(server.TimeoutSeconds, 3, 120)));
            var bearer = server.UseBearerCredential ? ReadCredential(server.Id) : null;
            IReadOnlyList<McpToolDefinition> tools = [];
            var result = await UseConnectionAsync(server, bearer, async (session, token) =>
            {
                tools = await session.ListToolsAsync(token).ConfigureAwait(false);
                var transport = server.Transport == McpTransportKind.Stdio ? "stdio" : "HTTP";
                return new McpServerConnectionTestResult(true, tools.Count, "MCP " + transport + " server initialized and returned its tool list.");
            }, bounded.Token).ConfigureAwait(false);
            await CacheDiscoveredToolsAsync(server, tools, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new McpServerConnectionTestResult(false, 0, "MCP server did not complete initialization within the configured timeout.");
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException or JsonException or UnauthorizedAccessException)
        {
            return new McpServerConnectionTestResult(false, 0, error.Message);
        }
    }

    public Task<McpBearerCredentialStatus> GetBearerCredentialStatusAsync(string id, CancellationToken cancellationToken)
    {
        if (credentialStore is null)
        {
            return Task.FromResult(new McpBearerCredentialStatus(true, false, false, "unavailable", "No secure credential store is configured."));
        }

        var read = credentialStore.Read(CredentialKey(id));
        var present = read.Status == ISecureCredentialStore.ReadStatus.Found && !string.IsNullOrWhiteSpace(read.Value);
        var diagnostic = read.Status switch
        {
            ISecureCredentialStore.ReadStatus.Found => "Bearer credential is stored in the OS secure credential store.",
            ISecureCredentialStore.ReadStatus.NotFound => "No bearer credential is stored for this MCP server.",
            _ => read.Error,
        };
        return Task.FromResult(new McpBearerCredentialStatus(true, present, credentialStore.IsAvailable, credentialStore.BackendName, diagnostic));
    }

    public Task<McpBearerCredentialMutationResult> SetBearerCredentialAsync(string id, string credential, CancellationToken cancellationToken)
    {
        var normalized = (credential ?? string.Empty).Trim();
        if (normalized.Length is 0 or > 4096 || normalized.Any(char.IsControl))
        {
            return Task.FromResult(new McpBearerCredentialMutationResult(false, "Bearer credential must be 1–4096 visible characters."));
        }

        if (credentialStore is null || !credentialStore.IsAvailable)
        {
            return Task.FromResult(new McpBearerCredentialMutationResult(false, "OS secure credential store is unavailable."));
        }

        var result = credentialStore.TryWrite(CredentialKey(id), normalized, out var failure)
            ? new McpBearerCredentialMutationResult(true, "Bearer credential saved in the OS secure credential store.")
            : new McpBearerCredentialMutationResult(false, failure);
        if (result.Success)
        {
            InvalidateConnections(id);
        }

        return Task.FromResult(result);
    }

    public Task<McpBearerCredentialMutationResult> ClearBearerCredentialAsync(string id, CancellationToken cancellationToken)
    {
        if (credentialStore is null)
        {
            return Task.FromResult(new McpBearerCredentialMutationResult(false, "OS secure credential store is unavailable."));
        }

        var result = credentialStore.TryDelete(CredentialKey(id), out var failure)
            ? new McpBearerCredentialMutationResult(true, "Bearer credential removed.")
            : new McpBearerCredentialMutationResult(false, failure);
        if (result.Success)
        {
            InvalidateConnections(id);
        }

        return Task.FromResult(result);
    }

    public async Task<McpToolInvocationResult> InvokeToolAsync(string id, string toolName, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(toolName) || toolName.Length > 200 || toolName.Any(char.IsControl))
        {
            return new McpToolInvocationResult(false, "MCP tool name must be 1–200 visible characters.");
        }

        var server = (await ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (server is null)
        {
            return new McpToolInvocationResult(false, "MCP server not found.");
        }

        if (!server.Enabled)
        {
            return new McpToolInvocationResult(false, "MCP server is disabled.");
        }

        if (server.TrustLevel == McpTrustLevel.Untrusted)
            return new McpToolInvocationResult(false,"Разрешите вызовы сервера в настройках MCP.");
        JsonObject normalizedArguments;
        try
        {
            normalizedArguments = NormalizeArguments(arguments);
        }
        catch (InvalidOperationException error)
        {
            return new McpToolInvocationResult(false, error.Message);
        }

        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bounded.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(server.TimeoutSeconds, 3, 120)));
            var bearer = server.UseBearerCredential ? ReadCredential(server.Id) : null;
            if (SecretTextRedactor.ContainsLikelySecret(normalizedArguments.ToJsonString()))
                return new McpToolInvocationResult(false,"В аргументах MCP обнаружен секрет.");
            if (server.TrustLevel == McpTrustLevel.ReadOnly)
            {
                var known = await UseConnectionAsync(server,bearer,(session,t)=>session.ListToolsAsync(t),bounded.Token).ConfigureAwait(false);
                if (!known.Any(x => x.Name == toolName && x.ReadOnly))
                    return new McpToolInvocationResult(false,"У инструмента нет признака readOnlyHint.");
            }
            var response = await UseConnectionAsync(server, bearer, (session, token) =>
                session.CallToolAsync(toolName, normalizedArguments, token), bounded.Token).ConfigureAwait(false);
            var result = InterpretToolResponse(response);
            return string.IsNullOrEmpty(bearer) ? result : result with
            {
                Text = result.Text?.Replace(bearer,"[скрыто]",StringComparison.Ordinal),
                Message = result.Message.Replace(bearer,"[скрыто]",StringComparison.Ordinal)
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new McpToolInvocationResult(false, "MCP tool invocation exceeded the configured timeout; the MCP server connection was stopped.");
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException or JsonException or UnauthorizedAccessException)
        {
            return new McpToolInvocationResult(false, error.Message);
        }
    }

    private async Task<TResult> UseConnectionAsync<TResult>(McpServerDefinition server, string? bearer, Func<IMcpClientSession, CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken)
    {
        var key = ConnectionKey(server);
        while (true)
        {
            var connection = _connections.GetOrAdd(key, static _ => new CachedMcpConnection());
            await connection.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (connection.Retired)
                {
                    continue;
                }

                if (connection.Session is null || !connection.Session.IsAlive)
                {
                    connection.DisposeSession();
                    connection.Session = server.Transport == McpTransportKind.Stdio
                        ? await McpStdioSession.ConnectAsync(server, cancellationToken).ConfigureAwait(false)
                        : await McpStreamableHttpSession.ConnectAsync(server, bearer, cancellationToken).ConfigureAwait(false);
                }

                try
                {
                    return await operation(connection.Session, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    connection.DisposeSession();
                    throw;
                }
            }
            finally
            {
                connection.Gate.Release();
            }
        }
    }

    private static string ConnectionKey(McpServerDefinition server) => server.Id + ':' + ConfigurationHash(server);

    private static string ConfigurationHash(McpServerDefinition server)
    {
        var configuration = string.Join('|',
            server.Transport,
            server.Command,
            server.Url ?? string.Empty,
            string.Join('\u001f', server.Arguments),
            server.WorkingDirectory ?? string.Empty,
            server.TimeoutSeconds,
            server.UseBearerCredential);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuration)));
    }

    private void InvalidateConnections(string id)
    {
        foreach (var pair in _connections)
        {
            if (!pair.Key.StartsWith(id + ':', StringComparison.Ordinal) || !_connections.TryRemove(pair.Key, out var connection))
            {
                continue;
            }

            connection.RetireWhenIdle();
        }
    }

    public async Task<IReadOnlyList<McpDiscoveredTool>> ListEnabledToolsAsync(CancellationToken cancellationToken)
    {
        var servers = (await ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(server => server.Enabled)
            .ToArray();
        var cache = await GetDiscoveryCacheAsync(cancellationToken).ConfigureAwait(false);
        var refresh = servers.Where(s => s.TrustLevel != McpTrustLevel.Untrusted)
            .Where(server => !cache.TryGetValue(server.Id, out var entry)
                || entry.ConfigurationHash != ConfigurationHash(server)
                || DateTimeOffset.UtcNow - entry.DiscoveredAt > TimeSpan.FromMinutes(10))
            .ToArray();
        if (refresh.Length != 0)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(TimeSpan.FromSeconds(20));
            foreach (var server in refresh)
            {
                if (budget.IsCancellationRequested)
                {
                    break;
                }

                try
                {
                    await RefreshServerToolsAsync(server.Id, budget.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }

            cache = await GetDiscoveryCacheAsync(cancellationToken).ConfigureAwait(false);
        }

        return servers.SelectMany(server =>
            cache.TryGetValue(server.Id, out var entry) && entry.ConfigurationHash == ConfigurationHash(server)
                ? entry.Tools.Select(tool => ToDiscoveredTool(server, tool, entry.DiscoveredAt))
                : Enumerable.Empty<McpDiscoveredTool>())
            .Take(256)
            .ToArray();
    }

    public async Task<IReadOnlyList<McpDiscoveredTool>> RefreshServerToolsAsync(string serverId, CancellationToken cancellationToken)
    {
        var server = (await ListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(item => string.Equals(item.Id, serverId, StringComparison.Ordinal));
        if (server is null || !server.Enabled)
        {
            return [];
        }

        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bounded.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(server.TimeoutSeconds, 3, 120)));
            var bearer = server.UseBearerCredential ? ReadCredential(server.Id) : null;
            var tools = await UseConnectionAsync(server, bearer, (session, token) => session.ListToolsAsync(token), bounded.Token).ConfigureAwait(false);
            var discoveredAt = DateTimeOffset.UtcNow;
            await CacheDiscoveredToolsAsync(server, tools, discoveredAt, cancellationToken).ConfigureAwait(false);
            return tools.Select(tool => ToDiscoveredTool(server, tool, discoveredAt)).ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException or JsonException or UnauthorizedAccessException or OperationCanceledException)
        {
            return [];
        }
    }

    private static McpDiscoveredTool ToDiscoveredTool(McpServerDefinition server, McpToolDefinition tool, DateTimeOffset discoveredAt) =>
        new(server.Id, server.DisplayName, tool.Name, tool.Description, tool.InputSchemaJson, discoveredAt);

    private static McpDiscoveredTool ToDiscoveredTool(McpServerDefinition server, CachedDiscoveryTool tool, DateTimeOffset discoveredAt) =>
        new(server.Id, server.DisplayName, tool.Name, tool.Description, tool.InputSchemaJson, discoveredAt);

    private async Task<Dictionary<string, CachedDiscoveryEntry>> GetDiscoveryCacheAsync(CancellationToken cancellationToken)
    {
        if (_discoveryCache is not null)
        {
            return new Dictionary<string, CachedDiscoveryEntry>(_discoveryCache, StringComparer.Ordinal);
        }

        await _discoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _discoveryCache ??= await LoadDiscoveryCacheUnsafeAsync(cancellationToken).ConfigureAwait(false);
            return new Dictionary<string, CachedDiscoveryEntry>(_discoveryCache, StringComparer.Ordinal);
        }
        finally
        {
            _discoveryGate.Release();
        }
    }

    private async Task CacheDiscoveredToolsAsync(McpServerDefinition server, IReadOnlyList<McpToolDefinition> tools, DateTimeOffset discoveredAt, CancellationToken cancellationToken)
    {
        await _discoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _discoveryCache ??= await LoadDiscoveryCacheUnsafeAsync(cancellationToken).ConfigureAwait(false);
            _discoveryCache[server.Id] = new CachedDiscoveryEntry
            {
                ServerId = server.Id,
                ConfigurationHash = ConfigurationHash(server),
                DiscoveredAt = discoveredAt,
                Tools = tools.Take(64).Select(tool => new CachedDiscoveryTool
                {
                    Name = tool.Name,
                    Description = tool.Description,
                    InputSchemaJson = tool.InputSchemaJson,
                }).ToList(),
            };
            SaveDiscoveryCacheUnsafe();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        finally
        {
            _discoveryGate.Release();
        }
    }

    private async Task<Dictionary<string, CachedDiscoveryEntry>> LoadDiscoveryCacheUnsafeAsync(CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, CachedDiscoveryEntry>(StringComparer.Ordinal);
        if (!File.Exists(_discoveryCachePath) || new FileInfo(_discoveryCachePath).Length > 1024 * 1024)
        {
            return result;
        }

        try
        {
            await using var stream = File.OpenRead(_discoveryCachePath);
            var document = await JsonSerializer.DeserializeAsync<DiscoveryCacheDocument>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            foreach (var entry in document?.Servers.Take(MaxServers) ?? Enumerable.Empty<CachedDiscoveryEntry>())
            {
                if (string.IsNullOrWhiteSpace(entry.ServerId) || entry.ServerId.Length > 64 || entry.Tools.Count > 64)
                {
                    continue;
                }

                entry.Tools = entry.Tools
                    .Where(tool => !string.IsNullOrWhiteSpace(tool.Name) && tool.Name.Length <= 200)
                    .Take(64)
                    .ToList();
                result[entry.ServerId] = entry;
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
        }

        return result;
    }

    private void SaveDiscoveryCacheUnsafe()
    {
        if (_discoveryCache is null)
        {
            return;
        }

        var directory = Path.GetDirectoryName(_discoveryCachePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] bytes = SerializeDiscoveryCache();
        foreach (var oldest in _discoveryCache.Values.OrderBy(entry => entry.DiscoveredAt).ToArray())
        {
            if (bytes.Length <= 1024 * 1024 || oldest.ServerId == _discoveryCache.Values.OrderByDescending(entry => entry.DiscoveredAt).First().ServerId)
            {
                break;
            }

            _discoveryCache.Remove(oldest.ServerId);
            bytes = SerializeDiscoveryCache();
        }

        if (bytes.Length > 1024 * 1024)
        {
            return;
        }

        var tempPath = _discoveryCachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, _discoveryCachePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }

        byte[] SerializeDiscoveryCache() => JsonSerializer.SerializeToUtf8Bytes(
            new DiscoveryCacheDocument { Servers = _discoveryCache.Values.OrderBy(entry => entry.ServerId, StringComparer.Ordinal).ToList() },
            JsonOptions);
    }

    private static string DeriveDiscoveryCachePath(string path)
    {
        var directory = Path.GetDirectoryName(path);
        return Path.Combine(string.IsNullOrWhiteSpace(directory) ? "." : directory, "mcp_discovery.json");
    }

    private sealed class DiscoveryCacheDocument
    {
        public List<CachedDiscoveryEntry> Servers { get; set; } = [];
    }

    private sealed class CachedDiscoveryEntry
    {
        public string ServerId { get; set; } = string.Empty;
        public string ConfigurationHash { get; set; } = string.Empty;
        public DateTimeOffset DiscoveredAt { get; set; }
        public List<CachedDiscoveryTool> Tools { get; set; } = [];
    }

    private sealed class CachedDiscoveryTool
    {
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public string? InputSchemaJson { get; set; }
    }


    private sealed class CachedMcpConnection
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public IMcpClientSession? Session { get; set; }
        public bool Retired { get; private set; }

        public void DisposeSession()
        {
            Session?.Dispose();
            Session = null;
        }

        public void RetireWhenIdle()
        {
            _ = Task.Run(async () =>
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    Retired = true;
                    DisposeSession();
                }
                finally
                {
                    Gate.Release();
                }
            });
        }
    }

    private static JsonObject NormalizeArguments(IReadOnlyDictionary<string, object?> arguments)
    {
        if (arguments.Count > 64)
        {
            throw new InvalidOperationException("MCP tool arguments are limited to 64 top-level properties.");
        }

        var result = new JsonObject();
        foreach (var pair in arguments)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 100 || pair.Key.Any(char.IsControl))
            {
                throw new InvalidOperationException("MCP tool argument names must be 1–100 visible characters.");
            }

            result[pair.Key] = ConvertArgumentValue(pair.Value, depth: 0);
        }

        if (result.ToJsonString().Length > 64 * 1024)
        {
            throw new InvalidOperationException("MCP tool arguments exceed the bounded 64 KiB serialized size.");
        }

        return result;
    }

    private static JsonNode? ConvertArgumentValue(object? value, int depth)
    {
        if (depth > 8)
        {
            throw new InvalidOperationException("MCP tool arguments may not be nested deeper than 8 levels.");
        }

        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return JsonNode.Parse(node.ToJsonString());
            case JsonElement element:
                return JsonNode.Parse(element.GetRawText());
            case string text:
                return JsonValue.Create(text);
            case bool boolean:
                return JsonValue.Create(boolean);
            case byte byteValue:
                return JsonValue.Create(byteValue);
            case short shortValue:
                return JsonValue.Create(shortValue);
            case int intValue:
                return JsonValue.Create(intValue);
            case long longValue:
                return JsonValue.Create(longValue);
            case float floatValue:
                return JsonValue.Create(floatValue);
            case double doubleValue:
                return JsonValue.Create(doubleValue);
            case decimal decimalValue:
                return JsonValue.Create(decimalValue);
            case IReadOnlyDictionary<string, object?> readOnlyDictionary:
                var readOnlyObject = new JsonObject();
                foreach (var pair in readOnlyDictionary)
                {
                    readOnlyObject[pair.Key] = ConvertArgumentValue(pair.Value, depth + 1);
                }

                return readOnlyObject;
            case System.Collections.IDictionary dictionary:
                var objectValue = new JsonObject();
                foreach (System.Collections.DictionaryEntry pair in dictionary)
                {
                    if (pair.Key is not string key)
                    {
                        throw new InvalidOperationException("MCP tool argument object keys must be strings.");
                    }

                    objectValue[key] = ConvertArgumentValue(pair.Value, depth + 1);
                }

                return objectValue;
            case System.Collections.IEnumerable enumerable when value is not string:
                var array = new JsonArray();
                var count = 0;
                foreach (var item in enumerable)
                {
                    if (++count > 256)
                    {
                        throw new InvalidOperationException("MCP tool argument arrays are limited to 256 items.");
                    }

                    array.Add(ConvertArgumentValue(item, depth + 1));
                }

                return array;
            default:
                throw new InvalidOperationException("MCP tool argument values must be JSON primitives, arrays or objects.");
        }
    }

    private static McpToolInvocationResult InterpretToolResponse(JsonObject response)
    {
        if (response["error"] is JsonObject error)
        {
            var message = error["message"]?.GetValue<string>() ?? "unknown MCP JSON-RPC error";
            return new McpToolInvocationResult(false, "MCP server returned an error: " + SecretTextRedactor.Redact(message), IsError: true);
        }

        if (response["result"] is not JsonObject result)
        {
            return new McpToolInvocationResult(false, "MCP server returned a malformed tools/call response.", IsError: true);
        }

        var isError = result["isError"]?.GetValue<bool>() is true;
        var text = ExtractResultText(result);
        return isError
            ? new McpToolInvocationResult(false, "MCP tool reported an execution error.", text, IsError: true)
            : new McpToolInvocationResult(true, "MCP tool executed successfully.", text);
    }

    private static string? ExtractResultText(JsonObject result)
    {
        var builder = new StringBuilder();
        if (result["content"] is JsonArray content)
        {
            foreach (var item in content)
            {
                if (item is not JsonObject entry)
                {
                    continue;
                }

                var type = entry["type"]?.GetValue<string>() ?? string.Empty;
                string? part = type switch
                {
                    "text" => entry["text"]?.GetValue<string>(),
                    "image" => "[image content omitted]",
                    "audio" => "[audio content omitted]",
                    "resource" => entry["resource"]?["text"]?.GetValue<string>() ?? entry["resource"]?["uri"]?.GetValue<string>(),
                    _ => null,
                };
                if (!string.IsNullOrWhiteSpace(part))
                {
                    if (builder.Length != 0)
                    {
                        builder.Append("\n\n");
                    }

                    builder.Append(part);
                }
            }
        }

        if (builder.Length == 0 && result["structuredContent"] is JsonNode structured)
        {
            builder.Append(structured.ToJsonString());
        }

        if (builder.Length == 0)
        {
            return null;
        }

        const int maxOutputCharacters = 64 * 1024;
        var text = SecretTextRedactor.Redact(builder.ToString());
        return text.Length <= maxOutputCharacters ? text : text[..maxOutputCharacters] + "\n[output truncated]";
    }

    private async Task<IReadOnlyList<McpServerDefinition>> LoadUnsafeAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(storePath))
        {
            return [];
        }

        if (new FileInfo(storePath).Length > 512 * 1024)
        {
            throw new InvalidOperationException("MCP server catalog exceeds the bounded 512 KiB size.");
        }

        await using var stream = File.OpenRead(storePath);
        var servers = await JsonSerializer.DeserializeAsync<List<McpServerDefinition>>(stream, JsonOptions, cancellationToken).ConfigureAwait(false) ?? [];
        return servers.Where(server => IdPattern().IsMatch(server.Id)).Take(MaxServers).ToArray();
    }

    private async Task SaveUnsafeAsync(IReadOnlyList<McpServerDefinition> servers, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(storePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = storePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, servers, JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, storePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static McpServerDefinition NormalizeAndValidate(McpServerDefinition server)
    {
        var id = (server.Id ?? string.Empty).Trim();
        var displayName = (server.DisplayName ?? string.Empty).Trim();
        var command = (server.Command ?? string.Empty).Trim();
        var url = string.IsNullOrWhiteSpace(server.Url) ? null : server.Url.Trim();
        var workingDirectory = string.IsNullOrWhiteSpace(server.WorkingDirectory) ? null : server.WorkingDirectory.Trim();
        if (!IdPattern().IsMatch(id))
        {
            throw new InvalidOperationException("MCP server id must be 1–64 letters, digits, '-' or '_'.");
        }

        if (displayName.Length is 0 or > 80 || displayName.Any(char.IsControl))
        {
            throw new InvalidOperationException("MCP server display name must be 1–80 visible characters.");
        }

        if (server.Arguments.Count > 64 || server.Arguments.Any(argument => argument.Length > 512 || argument.Any(char.IsControl)))
        {
            throw new InvalidOperationException("MCP arguments are limited to 64 arguments of 512 visible characters each.");
        }

        if (server.TimeoutSeconds is < 3 or > 120)
        {
            throw new InvalidOperationException("MCP timeout must be 3–120 seconds.");
        }

        if (workingDirectory is not null && (!Path.IsPathFullyQualified(workingDirectory) || !Directory.Exists(workingDirectory)))
        {
            throw new InvalidOperationException("MCP working directory must be an existing absolute directory.");
        }

        if (server.Transport == McpTransportKind.Stdio)
        {
            if (command.Length is 0 or > 500 || command.Any(char.IsControl))
            {
                throw new InvalidOperationException("MCP stdio command must be one bounded executable path or executable name.");
            }
        }
        else
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0)
            {
                throw new InvalidOperationException("MCP HTTP transport requires HTTPS, or plain HTTP only on a loopback host, without embedded credentials.");
            }

            var secureHttps = uri.Scheme == Uri.UriSchemeHttps;
            var loopbackHttp = uri.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(uri.Host);
            if (!secureHttps && !loopbackHttp)
            {
                throw new InvalidOperationException("MCP HTTP transport requires HTTPS, or plain HTTP only on a loopback host, without embedded credentials.");
            }

            if ((url?.Length ?? 0) > 1000)
            {
                throw new InvalidOperationException("MCP URL is limited to 1000 characters.");
            }
        }

        return server with
        {
            Id = id,
            DisplayName = displayName,
            Command = command,
            Arguments = server.Arguments.Select(argument => argument.Trim()).ToArray(),
            Url = url,
            WorkingDirectory = workingDirectory,
            UseBearerCredential = server.Transport == McpTransportKind.StreamableHttp && server.UseBearerCredential,
        };
    }


    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.Ordinal)
        || (System.Net.IPAddress.TryParse(host, out var address) && System.Net.IPAddress.IsLoopback(address));

    private string? ReadCredential(string id)
    {
        if (credentialStore is null)
        {
            return null;
        }

        var read = credentialStore.Read(CredentialKey(id));
        return read.Status == ISecureCredentialStore.ReadStatus.Found ? read.Value : null;
    }

    private static string CredentialKey(string id) => "artas.mcp." + id;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
