using System.Text;
using Artas.Core.Errors;
using Artas.Execution.Tools;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Fonts;

namespace Artas.Execution.Search;

internal static class SearchableTextExtractor
{
    public const long PlainTextMaxFileBytes = 2L * 1024 * 1024;
    public const long OfficeMaxFileBytes = 10L * 1024 * 1024;
    public const int ExtractedMaxChars = 200_000;

    static SearchableTextExtractor()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static ExtractionResult Extract(string path, long size, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(path);
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (size > OfficeMaxFileBytes)
            {
                return ExtractionResult.Skip(ExtractionSkipReason.Large);
            }

            try
            {
                var extraction = PdfTextExtractor.Extract(path, ExtractedMaxChars, cancellationToken);
                return new ExtractionResult(extraction.Text, extraction.Truncated, ExtractionSkipReason.None);
            }
            catch (Exception ex) when (ex is PdfDocumentEncryptedException or PdfDocumentFormatException or InvalidFontFormatException or CorruptCompressedDataException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or NotSupportedException or OverflowException)
            {
                return ExtractionResult.Skip(ExtractionSkipReason.Unreadable);
            }
        }

        if (OfficeDocumentEditor.IsOfficeDocument(extension))
        {
            if (size > OfficeMaxFileBytes)
            {
                return ExtractionResult.Skip(ExtractionSkipReason.Large);
            }

            try
            {
                var text = OfficeDocumentEditor.ReadText(path, extension, ExtractedMaxChars, cancellationToken);
                var truncated = text.Contains("document output truncated", StringComparison.Ordinal) || text.Length >= ExtractedMaxChars;
                return new ExtractionResult(text.Length <= ExtractedMaxChars ? text : text[..ExtractedMaxChars], truncated, ExtractionSkipReason.None);
            }
            catch (Exception ex) when (ex is ArtasException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return ExtractionResult.Skip(ExtractionSkipReason.Unreadable);
            }
        }

        if (extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            if (size > OfficeMaxFileBytes)
            {
                return ExtractionResult.Skip(ExtractionSkipReason.Large);
            }

            try
            {
                var text = RtfTextExtractor.Extract(path, cancellationToken);
                return new ExtractionResult(text.Length <= ExtractedMaxChars ? text : text[..ExtractedMaxChars], text.Length > ExtractedMaxChars, ExtractionSkipReason.None);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return ExtractionResult.Skip(ExtractionSkipReason.Unreadable);
            }
        }

        if (size > PlainTextMaxFileBytes)
        {
            return ExtractionResult.Skip(ExtractionSkipReason.Large);
        }

        byte[] raw;
        try
        {
            raw = ReadPlainTextAtMost(path);
        }
        catch (InvalidDataException)
        {
            return ExtractionResult.Skip(ExtractionSkipReason.Large);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ExtractionResult.Skip(ExtractionSkipReason.Unreadable);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (raw.AsSpan(0, Math.Min(raw.Length, 4096)).Contains((byte)0))
        {
            return ExtractionResult.Skip(ExtractionSkipReason.Binary);
        }

        var decoded = DecodePlainText(raw);
        return decoded is null
            ? ExtractionResult.Skip(ExtractionSkipReason.Binary)
            : new ExtractionResult(decoded.Length <= ExtractedMaxChars ? decoded : decoded[..ExtractedMaxChars], decoded.Length > ExtractedMaxChars, ExtractionSkipReason.None);
    }

    private static byte[] ReadPlainTextAtMost(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > PlainTextMaxFileBytes)
        {
            throw new InvalidDataException("Plaintext file exceeds the bounded search size.");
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

    private static string? DecodePlainText(byte[] raw)
    {
        if (raw.Length >= 2 && raw[0] == 0xff && raw[1] == 0xfe)
        {
            return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        }

        if (raw.Length >= 2 && raw[0] == 0xfe && raw[1] == 0xff)
        {
            return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
        }

        if (raw.Length >= 3 && raw[0] == 0xef && raw[1] == 0xbb && raw[2] == 0xbf)
        {
            try
            {
                return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw, 3, raw.Length - 3);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(1251).GetString(raw, 3, raw.Length - 3);
            }
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1251).GetString(raw);
        }
    }

    internal enum ExtractionSkipReason
    {
        None,
        Large,
        Binary,
        Unreadable,
    }

    internal sealed record ExtractionResult(string? Text, bool Truncated, ExtractionSkipReason SkipReason)
    {
        public static ExtractionResult Skip(ExtractionSkipReason reason) => new(null, false, reason);
    }
}
