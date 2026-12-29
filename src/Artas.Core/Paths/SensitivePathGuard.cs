using Artas.Core.Errors;

namespace Artas.Core.Paths;

public static class SensitivePathGuard
{
    private static readonly HashSet<string> CredentialStoreDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".gnupg", ".aws", ".azure", ".kube",
    };

    private static readonly HashSet<string> SensitiveEntryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "credentials", "secrets", ".netrc", ".pgpass", ".git-credentials",
    };

    private static readonly HashSet<string> SensitiveSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".pfx", ".p12", ".kdbx", ".env",
    };

    public static string? GetReason(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string? fileName = null;
        foreach (var component in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (component.Length == 0)
            {
                continue;
            }

            if (CredentialStoreDirectories.Contains(component))
            {
                return "path belongs to a system credential store";
            }

            fileName = component;
        }

        if (fileName is null)
        {
            return null;
        }

        if (SensitiveEntryNames.Contains(fileName)
            || fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("id_rsa.", StringComparison.OrdinalIgnoreCase)
            || fileName.StartsWith("id_ed25519.", StringComparison.OrdinalIgnoreCase))
        {
            return "path looks like a secret store";
        }

        return SensitiveSuffixes.Contains(Path.GetExtension(fileName))
            ? "path looks like a key or secret store"
            : null;
    }

    public static void EnsureNotSensitive(string path)
    {
        if (GetReason(path) is { } reason)
        {
            throw new ArtasException(ArtasErrorCode.ProtectedPath, $"Access denied: {reason}. Autonomous file tools do not read, copy, transform or delete secrets.", path);
        }
    }
}
