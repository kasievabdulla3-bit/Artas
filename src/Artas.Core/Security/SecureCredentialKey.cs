namespace Artas.Core.Security;

public static class SecureCredentialKey
{
    public static bool IsValid(string key) =>
        key.Length is > 0 and <= 128 && key.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');
}
