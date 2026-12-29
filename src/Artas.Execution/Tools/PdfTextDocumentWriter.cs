using System.Text;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Fonts;

namespace Artas.Execution.Tools;

internal static class PdfTextDocumentWriter
{
    private const int MaxChars = 200000;
    private const int MaxPages = 200;
    private const float PageWidth = 595.28f;
    private const float PageHeight = 841.89f;
    private const float MarginX = 48f;
    private const float TopBaseline = 66f;
    private const float BottomMargin = 48f;
    private const float FontSize = 11f;
    private const float LineHeight = 15.5f;

    public static bool IsExpectedWriteOrVerificationFailure(Exception exception) =>
        exception is InvalidDataException or ArgumentException or NotSupportedException
            or PdfDocumentFormatException or InvalidFontFormatException or CorruptCompressedDataException;

    public static void Write(string path, string content)
    {
        if (content.Length > MaxChars)
        {
            throw new ArgumentOutOfRangeException(nameof(content), "PDF text exceeds the bounded one-step writing limit.");
        }

        if (content.Any(character => char.IsControl(character) && character is not '\n' and not '\r' and not '\t'))
        {
            throw new InvalidDataException("PDF text contains unsupported control characters; no partial file was written intentionally.");
        }

        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\t", "    ", StringComparison.Ordinal);
        using var typeface = SelectTypeface(normalized);
        using var font = new SKFont(typeface, FontSize);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        var maxWidth = PageWidth - MarginX * 2;
        var lines = WrapLines(normalized, font, paint, maxWidth);
        var linesPerPage = Math.Max(1, (int)((PageHeight - TopBaseline - BottomMargin) / LineHeight));
        var pageCount = Math.Max(1, (lines.Count + linesPerPage - 1) / linesPerPage);
        if (pageCount > MaxPages)
        {
            throw new ArgumentOutOfRangeException(nameof(content), $"PDF text would require more than {MaxPages} bounded simple-layout pages.");
        }

        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var document = SKDocument.CreatePdf(output) ?? throw new InvalidDataException("SkiaSharp PDF backend is unavailable on this platform.");
        for (var pageIndex = 0; pageIndex < pageCount; pageIndex++)
        {
            using var canvas = document.BeginPage(PageWidth, PageHeight);
            var firstLine = pageIndex * linesPerPage;
            var count = Math.Min(linesPerPage, lines.Count - firstLine);
            for (var lineIndex = 0; lineIndex < count; lineIndex++)
            {
                canvas.DrawText(lines[firstLine + lineIndex], MarginX, TopBaseline + lineIndex * LineHeight, font, paint);
            }

            document.EndPage();
        }

        document.Close();
    }

    public static void VerifyReadableText(string path, string expectedContent)
    {
        using var document = PdfDocument.Open(path);
        if (document.NumberOfPages < 1)
        {
            throw new InvalidDataException("Generated PDF has no pages.");
        }

        var expected = RemoveWhitespace(expectedContent.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\t", "    ", StringComparison.Ordinal));
        if (expected.Length == 0)
        {
            return;
        }

        var extracted = RemoveWhitespace(string.Join('\n', document.GetPages().Select(page => page.Text)));
        if (!extracted.Equals(expected, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Generated PDF opened structurally but its embedded text could not be read back faithfully.");
        }
    }

    private static string RemoveWhitespace(string text) =>
        string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

    private static SKTypeface SelectTypeface(string content)
    {
        var typeface = SKTypeface.CreateDefault();
        if (CoversText(typeface, content, out var missing))
        {
            return typeface;
        }

        var matched = missing == 0 ? null : SKFontManager.Default.MatchCharacter(missing);
        if (matched is not null && CoversText(matched, content, out _))
        {
            typeface.Dispose();
            return matched;
        }

        matched?.Dispose();
        typeface.Dispose();
        throw new InvalidDataException("Installed fonts do not cover all Unicode characters in the requested text; PDF writing was rejected instead of silently losing glyphs.");
    }

    private static bool CoversText(SKTypeface typeface, string content, out int firstMissing)
    {
        foreach (var rune in content.EnumerateRunes())
        {
            if (rune.Value is '\n' or '\r' or '\t')
            {
                continue;
            }

            if (!typeface.ContainsGlyph(rune.Value))
            {
                firstMissing = rune.Value;
                return false;
            }
        }

        firstMissing = 0;
        return true;
    }

    private static List<string> WrapLines(string content, SKFont font, SKPaint paint, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var sourceLine in content.Split('\n'))
        {
            if (sourceLine.Length == 0)
            {
                lines.Add(string.Empty);
                continue;
            }

            var remaining = sourceLine;
            while (remaining.Length != 0)
            {
                var count = font.BreakText(remaining, maxWidth, paint);
                if (count <= 0)
                {
                    count = 1;
                }

                if (count < remaining.Length)
                {
                    var whitespaceBreak = LastWhitespaceIndex(remaining, count);
                    if (whitespaceBreak > 0)
                    {
                        count = whitespaceBreak + 1;
                    }
                }

                lines.Add(remaining[..count].TrimEnd());
                remaining = remaining[count..].TrimStart();
            }
        }

        return lines;
    }

    private static int LastWhitespaceIndex(string text, int endExclusive)
    {
        for (var index = Math.Min(endExclusive, text.Length) - 1; index >= 0; index--)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                return index;
            }
        }

        return -1;
    }
}
