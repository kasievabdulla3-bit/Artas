using System.Globalization;
using System.Text;

namespace Artas.Core.Security;

public static class ExternalTextSanitizer
{
    public static string SanitizeSingleLine(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, maxChars));
        foreach (var character in text)
        {
            if (builder.Length >= maxChars)
            {
                break;
            }

            if (character is '\r' or '\n')
            {
                builder.Append('⏎');
            }
            else if (character == '\t')
            {
                builder.Append('⇥');
            }
            else if (char.IsControl(character) || CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                builder.Append('�');
            }
            else
            {
                builder.Append(character);
            }
        }

        if (text.Length > maxChars)
        {
            builder.Append('…');
        }

        return builder.ToString();
    }
}
