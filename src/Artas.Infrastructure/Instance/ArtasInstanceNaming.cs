using System.Security.Cryptography;
using System.Text;

namespace Artas.Infrastructure.Instance;

public static class ArtasInstanceNaming
{
    public static string MutexName(string dataDirectory) => "artas-instance-v1-" + StableDirectoryHash(dataDirectory);

    public static string ActivationPipeName(string dataDirectory) => "artas-activation-v1-" + StableDirectoryHash(dataDirectory);

    private static string StableDirectoryHash(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var canonical = Path.GetFullPath(dataDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows())
        {
            canonical = canonical.ToUpperInvariant();
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }
}
