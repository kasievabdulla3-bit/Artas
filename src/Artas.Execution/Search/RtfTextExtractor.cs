using System.Text;

namespace Artas.Execution.Search;

internal static class RtfTextExtractor
{
    private const long MaxFileBytes = 10L * 1024 * 1024;
    private const int MaxOutputChars = 200_000;

    private static readonly HashSet<string> Destinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "stylesheet", "info", "pict", "object", "objdata", "xmlnstbl",
        "generator", "colorschememapping", "themedata", "datastore", "annotations",
    };

    static RtfTextExtractor()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string Extract(string path, CancellationToken cancellationToken)
    {
        if (new FileInfo(path).Length > MaxFileBytes)
        {
            throw new InvalidDataException("RTF is larger than the bounded 10 MiB text-extraction limit.");
        }

        var raw = ReadAtMost(path, MaxFileBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var offset = 0;
        while (offset < raw.Length && char.IsWhiteSpace((char)raw[offset]))
        {
            offset++;
        }

        if (!raw.AsSpan(offset).StartsWith("{\\rtf"u8))
        {
            throw new InvalidDataException("File does not have an RTF header.");
        }

        var text = StripDestinations(Encoding.ASCII.GetString(raw));
        var ansiEncoding = text.Length >= 6 && text[..Math.Min(2000, text.Length)].Contains("\\ansicpg1251", StringComparison.Ordinal)
            ? Encoding.GetEncoding(1251)
            : Encoding.GetEncoding(1252);
        var output = new StringBuilder(Math.Min(text.Length, MaxOutputChars));
        var index = 0;
        while (index < text.Length && output.Length < MaxOutputChars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var character = text[index];
            if (character is '{' or '}' or '\r' or '\n')
            {
                index++;
                continue;
            }

            if (character != '\\')
            {
                output.Append(character);
                index++;
                continue;
            }

            if (index + 1 >= text.Length)
            {
                break;
            }

            var next = text[index + 1];
            if (next is '\\' or '{' or '}')
            {
                output.Append(next);
                index += 2;
                continue;
            }

            if (next == '\'' && index + 3 < text.Length)
            {
                if (byte.TryParse(text.AsSpan(index + 2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var value))
                {
                    output.Append(ansiEncoding.GetString([value]));
                }

                index += 4;
                continue;
            }

            if (!char.IsAsciiLetter(next))
            {
                if (next == '~')
                {
                    output.Append(' ');
                }
                else if (next == '_')
                {
                    output.Append('-');
                }

                index += 2;
                continue;
            }

            var cursor = index + 1;
            while (cursor < text.Length && char.IsAsciiLetter(text[cursor]))
            {
                cursor++;
            }

            var word = text[(index + 1)..cursor].ToLowerInvariant();
            var sign = 1;
            if (cursor < text.Length && text[cursor] == '-')
            {
                sign = -1;
                cursor++;
            }

            var number = 0;
            var hasNumber = false;
            while (cursor < text.Length && char.IsAsciiDigit(text[cursor]))
            {
                hasNumber = true;
                number = Math.Min(100_000, number * 10 + text[cursor] - '0');
                cursor++;
            }

            number *= sign;
            if (cursor < text.Length && text[cursor] == ' ')
            {
                cursor++;
            }

            var addition = string.Empty;
            if (word is "par" or "line")
            {
                addition = "\n";
            }
            else if (word == "tab")
            {
                addition = "\t";
            }
            else if (word == "emdash")
            {
                addition = "—";
            }
            else if (word == "endash")
            {
                addition = "–";
            }
            else if (word == "bullet")
            {
                addition = "•";
            }
            else if (word == "u" && hasNumber)
            {
                var unit = number < 0 ? number + 65536 : number;
                if (unit is >= 0 and <= 0xffff)
                {
                    addition = ((char)unit).ToString();
                }

                if (cursor < text.Length && text[cursor] is not ('\\' or '{' or '}'))
                {
                    cursor++;
                }
            }

            output.Append(addition);
            index = cursor;
        }

        return Sanitize(MergeSurrogatePairs(output.ToString())).Trim();
    }

    private static string Sanitize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (character == '\0')
            {
                continue;
            }

            builder.Append(char.IsControl(character) && character is not ('\n' or '\t') ? ' ' : character);
        }

        return builder.ToString();
    }

    private static byte[] ReadAtMost(string path, long maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > maxBytes)
        {
            throw new InvalidDataException("RTF is larger than the bounded 10 MiB text-extraction limit.");
        }

        var buffer = new byte[stream.Length];
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }

        return offset == buffer.Length ? buffer : buffer[..offset];
    }

    private static string StripDestinations(string text)
    {
        var output = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            if (text[index] == '{')
            {
                var rest = text[(index + 1)..Math.Min(text.Length, index + 33)].ToLowerInvariant();
                if (rest.StartsWith("\\*", StringComparison.Ordinal))
                {
                    rest = rest[2..];
                }

                if (Destinations.Any(destination => rest.StartsWith("\\" + destination, StringComparison.Ordinal)))
                {
                    var depth = 0;
                    var cursor = index;
                    var end = text.Length;
                    while (cursor < text.Length)
                    {
                        if (text[cursor] == '\\')
                        {
                            cursor += 2;
                            continue;
                        }

                        if (text[cursor] == '{')
                        {
                            depth++;
                        }
                        else if (text[cursor] == '}')
                        {
                            depth--;
                            if (depth <= 0)
                            {
                                end = cursor + 1;
                                break;
                            }
                        }

                        cursor++;
                    }

                    index = end;
                    continue;
                }
            }

            output.Append(text[index]);
            index++;
        }

        return output.ToString();
    }

    private static string MergeSurrogatePairs(string text)
    {
        var output = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                output.Append(text[index]);
                output.Append(text[index + 1]);
                index++;
            }
            else if (!char.IsSurrogate(text[index]))
            {
                output.Append(text[index]);
            }
        }

        return output.ToString();
    }
}
