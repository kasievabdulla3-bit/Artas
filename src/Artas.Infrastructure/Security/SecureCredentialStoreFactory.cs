using Artas.Core.Security;

namespace Artas.Infrastructure.Security;

public static class SecureCredentialStoreFactory
{
    public static ISecureCredentialStore Create()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsCredentialManagerStore();
        }


        return new UnsupportedSecureCredentialStore();
    }
}
