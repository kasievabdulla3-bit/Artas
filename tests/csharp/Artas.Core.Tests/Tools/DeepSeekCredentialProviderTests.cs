using Artas.AI.DeepSeek;
using Artas.Core.Security;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class DeepSeekCredentialProviderTests
{
    [Fact]
    public void SessionKeyIsAcceptedWithoutPersistingItAnywhere()
    {
        var provider = new SessionDeepSeekCredentialProvider();
        var key = "sk-test-" + new string('a', 32);

        Assert.True(provider.TrySetSessionApiKey(key, out var error));
        Assert.Equal(string.Empty, error);
        Assert.True(provider.TryGetApiKey(out var resolved));
        Assert.Equal(key, resolved);
        Assert.Equal("session", provider.Source);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("sk-test-with-spaces but spaces")]
    [InlineData("sk-test-with-newline\nabcdef")]
    public void InvalidSessionKeyShapeIsRejected(string candidate)
    {
        var provider = new SessionDeepSeekCredentialProvider();

        Assert.False(provider.TrySetSessionApiKey(candidate, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void ClearingSessionKeyFallsBackToMissingWithoutEnvironmentKey()
    {
        var provider = new SessionDeepSeekCredentialProvider();
        Assert.True(provider.TrySetSessionApiKey("sk-test-" + new string('a', 32), out _));

        provider.ClearSessionApiKey();

        Assert.False(provider.TryGetApiKey(out _));
        Assert.Equal("missing", provider.Source);
    }

    [Fact]
    public void PersistentKeyUsesSecureStoreAndNeverFallsBackToOrdinaryConfig()
    {
        var store = new MemorySecureCredentialStore();
        var provider = new SessionDeepSeekCredentialProvider(store);
        var key = "sk-test-" + new string('b', 32);

        Assert.True(provider.TrySetPersistentApiKey(key, out var error));
        Assert.Equal(string.Empty, error);
        Assert.Equal("keychain", provider.Source);
        Assert.True(provider.TryGetApiKey(out var resolved));
        Assert.Equal(key, resolved);
        Assert.Equal(key, store.StoredValue);
    }

    [Fact]
    public void SessionKeyOverridesPersistentUntilPersistentSaveReplacesIt()
    {
        var store = new MemorySecureCredentialStore();
        var provider = new SessionDeepSeekCredentialProvider(store);
        var persistent = "sk-test-" + new string('c', 32);
        var session = "sk-test-" + new string('d', 32);
        Assert.True(provider.TrySetPersistentApiKey(persistent, out _));
        Assert.True(provider.TrySetSessionApiKey(session, out _));

        Assert.True(provider.TryGetApiKey(out var resolved));
        Assert.Equal(session, resolved);

        Assert.True(provider.TrySetPersistentApiKey(persistent, out _));
        Assert.True(provider.TryGetApiKey(out resolved));
        Assert.Equal(persistent, resolved);
        Assert.Equal("keychain", provider.Source);
    }

    [Fact]
    public void ClearAllRemovesInMemoryAndPersistentKeys()
    {
        var store = new MemorySecureCredentialStore();
        var provider = new SessionDeepSeekCredentialProvider(store);
        Assert.True(provider.TrySetPersistentApiKey("sk-test-" + new string('e', 32), out _));

        Assert.True(provider.TryClearAllApiKeys(out var error));

        Assert.Equal(string.Empty, error);
        Assert.False(provider.TryGetApiKey(out _));
        Assert.Null(store.StoredValue);
        Assert.Equal("missing", provider.Source);
    }

    [Fact]
    public void SourceDoesNotUnlockOrReadKeychainEagerly()
    {
        var store = new MemorySecureCredentialStore();
        var provider = new SessionDeepSeekCredentialProvider(store);

        Assert.Equal("keychain-unverified", provider.Source);
        Assert.Equal(0, store.ReadCount);

        Assert.False(provider.TryGetApiKey(out _));
        Assert.Equal(1, store.ReadCount);
    }

    [Fact]
    public void UnavailableSecureStoreRejectsPersistenceWithoutWritingAnywhere()
    {
        var provider = new SessionDeepSeekCredentialProvider(new UnavailableSecureCredentialStore());
        var key = "sk-test-" + new string('f', 32);

        Assert.False(provider.TrySetPersistentApiKey(key, out var error));

        Assert.Contains("недоступно", error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(key, error);
        Assert.False(provider.TryGetApiKey(out _));
    }

    private sealed class MemorySecureCredentialStore : ISecureCredentialStore
    {
        public string BackendName => "memory-test";

        public bool IsAvailable => true;

        public string? StoredValue { get; private set; }

        public int ReadCount { get; private set; }

        public ISecureCredentialStore.ReadResult Read(string key)
        {
            ReadCount++;
            return StoredValue is null ? ISecureCredentialStore.ReadResult.NotFound() : ISecureCredentialStore.ReadResult.Found(StoredValue);
        }

        public bool TryWrite(string key, string value, out string failure)
        {
            StoredValue = value;
            failure = string.Empty;
            return true;
        }

        public bool TryDelete(string key, out string failure)
        {
            StoredValue = null;
            failure = string.Empty;
            return true;
        }
    }

    private sealed class UnavailableSecureCredentialStore : ISecureCredentialStore
    {
        public string BackendName => "unavailable-test";

        public bool IsAvailable => false;

        public ISecureCredentialStore.ReadResult Read(string key) =>
            ISecureCredentialStore.ReadResult.Unavailable("unavailable");

        public bool TryWrite(string key, string value, out string failure)
        {
            failure = "unavailable";
            return false;
        }

        public bool TryDelete(string key, out string failure)
        {
            failure = "unavailable";
            return false;
        }
    }
}
