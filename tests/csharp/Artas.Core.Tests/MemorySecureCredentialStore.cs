using System.Collections.Concurrent;
using Artas.Core.Security;

namespace Artas.Core.Tests.Integrations;

internal sealed class MemorySecureCredentialStore : ISecureCredentialStore
{
    private readonly ConcurrentDictionary<string, string> values = new(StringComparer.Ordinal);

    public string BackendName => "memory-test";

    public bool IsAvailable => true;

    public ISecureCredentialStore.ReadResult Read(string key) =>
        values.TryGetValue(key, out var value)
            ? ISecureCredentialStore.ReadResult.Found(value)
            : ISecureCredentialStore.ReadResult.NotFound();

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
