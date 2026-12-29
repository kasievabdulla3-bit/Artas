using Artas.Core.Security;

namespace Artas.Infrastructure.Security;

public sealed class UnsupportedSecureCredentialStore : ISecureCredentialStore
{
    public string BackendName => "unsupported";

    public bool IsAvailable => false;

    public ISecureCredentialStore.ReadResult Read(string key) =>
        ISecureCredentialStore.ReadResult.Unavailable("Безопасное системное хранилище ключей на этой платформе пока не поддерживается.");

    public bool TryWrite(string key, string value, out string failure)
    {
        failure = "Безопасное системное хранилище ключей на этой платформе пока не поддерживается.";
        return false;
    }

    public bool TryDelete(string key, out string failure)
    {
        failure = "Безопасное системное хранилище ключей на этой платформе пока не поддерживается.";
        return false;
    }
}
