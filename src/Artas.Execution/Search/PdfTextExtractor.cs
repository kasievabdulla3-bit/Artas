using System.Text;
using UglyToad.PdfPig;

namespace Artas.Execution.Search;

internal static class PdfTextExtractor
{
    private const int MaxPages = 256;

    public static PdfTextExtraction Extract(string path, int maxChars, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        using var document = PdfDocument.Open(stream, new ParsingOptions
        {
            UseLenientParsing = false,
            UseActualText = true,
        });
        var builder = new StringBuilder(Math.Min(maxChars, 8192));
        var truncated = false;
        var pagesRead = 0;
        foreach (var page in document.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pagesRead >= MaxPages)
            {
                truncated = true;
                break;
            }

            pagesRead++;
            AppendSanitized(builder, page.Text, maxChars + 1);
            if (builder.Length > maxChars)
            {
                truncated = true;
                break;
            }

            if (builder.Length != 0 && builder[^1] != '\n')
            {
                builder.Append('\n');
            }
        }

        var text = builder.ToString().TrimEnd('\r', '\n', ' ', '\t');
        if (text.Length > maxChars)
        {
            var safeLength = char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
            text = text[..safeLength];
            truncated = true;
        }

        return new PdfTextExtraction(text, truncated, pagesRead);
    }

    private static void AppendSanitized(StringBuilder builder, string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || builder.Length >= maxChars)
        {
            return;
        }

        var skipLineFeedAfterCarriageReturn = false;
        foreach (var character in text)
        {
            if (builder.Length >= maxChars)
            {
                return;
            }

            if (skipLineFeedAfterCarriageReturn && character == '\n')
            {
                skipLineFeedAfterCarriageReturn = false;
                continue;
            }

            skipLineFeedAfterCarriageReturn = false;
            if (character == '\0')
            {
                continue;
            }

            if (character == '\r')
            {
                builder.Append('\n');
                skipLineFeedAfterCarriageReturn = true;
                continue;
            }

            if (char.IsControl(character) && character is not ('\n' or '\t'))
            {
                builder.Append(' ');
                continue;
            }

            builder.Append(character);
        }
    }

    internal sealed record PdfTextExtraction(string Text, bool Truncated, int PagesRead);
}
