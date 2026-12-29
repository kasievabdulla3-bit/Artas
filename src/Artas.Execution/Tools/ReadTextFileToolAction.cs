using Artas.Core.Files;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Search;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Fonts;

namespace Artas.Execution.Tools;

public sealed class ReadTextFileToolAction(ISafeTextFileStore files) : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("read_text_file", "Read bounded UTF-8 text or extract bounded text from DOCX/XLSX/PPTX/PDF/RTF inside the trusted project root.", ToolRiskLevel.ReadOnly, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, relativePath) = ResolveTextFileScope(request, RequiredString(request, "path"), mustExist: true);
        var fullPath = SafePathResolver.ResolveWithin(root, relativePath, mustExist: true);
        return Validation(File.Exists(fullPath)
            ? ToolValidationResult.Allowed(fullPath)
            : ToolValidationResult.Blocked("Expected an existing file, not a directory.", fullPath));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, path) = ResolveTextFileScope(request, RequiredString(request, "path"), mustExist: true);
        var maxChars = request.Intent.Arguments.TryGetValue("max_chars", out var value) && value is int chars ? Math.Clamp(chars, 1, 100_000) : 20_000;
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: true);
        var extension = Path.GetExtension(fullPath);
        if (OfficeDocumentEditor.IsOfficeDocument(extension))
        {
            var documentText = await Task.Run(() => OfficeDocumentEditor.ReadText(fullPath, extension, maxChars, cancellationToken), cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success("Document text extracted.", SecretTextRedactor.Redact(documentText));
        }

        if (extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            string rtfText;
            try
            {
                rtfText = await Task.Run(() => RtfTextExtractor.Extract(fullPath, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return ToolExecutionResult.Blocked("RTF text could not be extracted safely within the bounded simple-text reader.", fullPath);
            }

            if (rtfText.Length == 0)
            {
                return ToolExecutionResult.Blocked("RTF contains no extractable simple text.", fullPath);
            }

            var truncated = rtfText.Length > maxChars;
            if (truncated)
            {
                var safeLength = char.IsHighSurrogate(rtfText[maxChars - 1]) ? maxChars - 1 : maxChars;
                rtfText = rtfText[..safeLength] + "\n… RTF output truncated";
            }

            return ToolExecutionResult.Success("RTF text extracted.", SecretTextRedactor.Redact(rtfText));
        }

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(fullPath).Length > SearchableTextExtractor.OfficeMaxFileBytes)
            {
                return ToolExecutionResult.Blocked("PDF is too large for bounded text extraction.", fullPath);
            }

            PdfTextExtractor.PdfTextExtraction extraction;
            try
            {
                extraction = await Task.Run(() => PdfTextExtractor.Extract(fullPath, maxChars, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is PdfDocumentEncryptedException or PdfDocumentFormatException or InvalidFontFormatException or CorruptCompressedDataException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or NotSupportedException or OverflowException)
            {
                return ToolExecutionResult.Blocked("PDF text could not be extracted safely; scanned/image-only content requires OCR, which is not implemented.", fullPath);
            }

            if (extraction.Text.Length == 0)
            {
                return ToolExecutionResult.Blocked("PDF contains no extractable text; scanned/image-only content requires OCR, which is not implemented.", fullPath);
            }

            var pdfText = extraction.Truncated ? extraction.Text + "\n… PDF output truncated" : extraction.Text;
            return ToolExecutionResult.Success("PDF text extracted.", SecretTextRedactor.Redact(pdfText));
        }

        var snapshot = await files.ReadPrefixAsync(root, path, maxChars, cancellationToken).ConfigureAwait(false);
        return ToolExecutionResult.Success("File read.", SecretTextRedactor.Redact(snapshot.Text));
    }
}
