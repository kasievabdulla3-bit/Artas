namespace Artas.Core.Appearance;

public static class CustomAccentColorText
{
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var text = value.Trim();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length == 3 && text.All(IsHex))
        {
            text = string.Concat(text.SelectMany(character => new[] { character, character }));
        }

        if (text.Length != 6 || !text.All(IsHex))
        {
            return false;
        }

        normalized = "#" + text.ToLowerInvariant();
        return true;
    }

    private static bool IsHex(char value) =>
        value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
}
