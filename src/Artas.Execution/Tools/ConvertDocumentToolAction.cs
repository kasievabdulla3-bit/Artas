using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;
using Artas.Execution.Search;
using Artas.Infrastructure.Files;

namespace Artas.Execution.Tools;

public sealed class ConvertDocumentToolAction : TrustedFileToolAction
{
    private const long MaxOutputChars = 200000;
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private static readonly HashSet<string> TargetFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".docx", ".xlsx", ".pptx", ".rtf", ".pdf",
    };

    public override ToolDefinition Definition { get; } = new("convert_document", "Convert one trusted document into bounded TXT/DOCX/XLSX/PPTX/RTF/PDF without overwrite, cloud upload, macros, or format fakery.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var plan = await ResolvePlanAsync(request, cancellationToken).ConfigureAwait(false);
        return plan.Error is not null
            ? ToolValidationResult.Blocked(plan.Error, plan.Target)
            : ToolValidationResult.Allowed(plan.Target);
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var plan = await ResolvePlanAsync(request, cancellationToken).ConfigureAwait(false);
        if (plan.Error is not null)
        {
            return ToolExecutionResult.Blocked(plan.Error);
        }

        var extraction = await Task.Run(() => SearchableTextExtractor.Extract(plan.Source!, new FileInfo(plan.Source!).Length, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (extraction.Text is null)
        {
            return ToolExecutionResult.Blocked(extraction.SkipReason switch
            {
                SearchableTextExtractor.ExtractionSkipReason.Large => "Source is too large for bounded one-step conversion.",
                SearchableTextExtractor.ExtractionSkipReason.Binary => "Source is binary; binary text extraction is not guessed in the C# migration.",
                _ => "Source text could not be decoded safely for conversion.",
            });
        }

        if (extraction.Truncated || extraction.Text.Length > MaxOutputChars)
        {
            return ToolExecutionResult.Blocked("Extracted text exceeds the bounded one-step conversion limit; partial conversion was not written.");
        }

        if (string.IsNullOrWhiteSpace(extraction.Text))
        {
            return ToolExecutionResult.Blocked("Source contains no extractable text; scanned/image-only PDF content requires OCR and no partial conversion was written.");
        }

        var parent = Path.GetDirectoryName(plan.Target!)!;
        Directory.CreateDirectory(parent);
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(parent) ?? parent);
            var required = Utf8NoBom.GetByteCount(extraction.Text) + 1024 * 1024;
            if (drive.AvailableFreeSpace < required)
            {
                return ToolExecutionResult.Blocked("Insufficient free space for the converted document.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
        }

        var staged = Path.Combine(parent, $".{Path.GetFileName(plan.Target!)}.{Guid.NewGuid():N}.convert-tmp");
        try
        {
            try
            {
                await Task.Run(() => WriteConverted(staged, plan.TargetFormat!, extraction.Text), cancellationToken).ConfigureAwait(false);
                await Task.Run(() => VerifyConverted(staged, plan.TargetFormat!, extraction.Text, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (plan.TargetFormat!.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && (PdfTextDocumentWriter.IsExpectedWriteOrVerificationFailure(ex)))
            {
                return ToolExecutionResult.Blocked("PDF conversion output was rejected instead of writing unfaithful or unreadable text.", ex.Message);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (PathOccupied(plan.Target!))
            {
                return ToolExecutionResult.Failed("Conversion target appeared while writing; overwrite was not performed.");
            }

            File.Move(staged, plan.Target!, overwrite: false);
            var size = new FileInfo(plan.Target!).Length;
            return ToolExecutionResult.Success(
                $"Converted {Path.GetFileName(plan.Source!)} to {plan.TargetFormat!.TrimStart('.').ToUpperInvariant()}.",
                $"{ExternalPath(plan.Source!)} → {ExternalPath(plan.Target!)}; output size {size} bytes; source was not modified.");
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    private static async Task<ConversionPlan> ResolvePlanAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var root = RequireRoot(request);
        string source;
        string target;
        string targetFormat;
        try
        {
            source = SafePathResolver.ResolveWithin(root, RequiredString(request, "source"), mustExist: true);
            targetFormat = "." + RequiredString(request, "target_format").Trim().TrimStart('.').ToLowerInvariant();
            if (!TargetFormats.Contains(targetFormat))
            {
                return new ConversionPlan(null, null, null, "Conversion output is limited to real TXT/DOCX/XLSX/PPTX/RTF/PDF encoders; legacy Office output is honestly not implemented yet.");
            }

            var destination = OptionalString(request, "destination");
            target = destination.Length == 0
                ? Path.ChangeExtension(source, targetFormat)
                : SafePathResolver.ResolveWithin(root, destination, mustExist: false);
            var directoryDestination = destination.Length != 0
                && (Directory.Exists(target) || destination.EndsWith(Path.DirectorySeparatorChar) || destination.EndsWith(Path.AltDirectorySeparatorChar));
            if (directoryDestination)
            {
                target = SafePathResolver.ResolveWithin(root, Path.GetRelativePath(root.FullPath, Path.Combine(target, Path.GetFileNameWithoutExtension(source) + targetFormat)), mustExist: false);
            }

            if (Path.GetExtension(target).Length == 0)
            {
                target += targetFormat;
                target = SafePathResolver.ResolveWithin(root, Path.GetRelativePath(root.FullPath, target), mustExist: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or ArtasException)
        {
            return new ConversionPlan(null, null, null, ex.Message);
        }

        if (!Path.GetExtension(target).Equals(targetFormat, StringComparison.OrdinalIgnoreCase))
        {
            return new ConversionPlan(source, target, targetFormat, $"Conversion target must end in {targetFormat}; writing a misleading extension is forbidden.");
        }

        if (TrustedRoot.PathsEqual(source, target))
        {
            return new ConversionPlan(source, target, targetFormat, "Source and conversion target are the same file; overwrite is forbidden.");
        }

        if (PathOccupied(target))
        {
            return new ConversionPlan(source, target, targetFormat, "Conversion target already exists; overwrite is forbidden.");
        }

        try
        {
            await TrustedBackupCatalog.RequireRegularFileAsync(source, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArtasException)
        {
            return new ConversionPlan(source, target, targetFormat, ex.Message);
        }

        return new ConversionPlan(source, target, targetFormat, null);
    }

    private static void WriteConverted(string path, string targetFormat, string text)
    {
        if (targetFormat.Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(path, text, Utf8NoBom);
            return;
        }

        if (targetFormat.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            RtfDocumentWriter.Write(path, text);
            return;
        }

        if (targetFormat.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            PdfTextDocumentWriter.Write(path, text);
            return;
        }

        OfficeDocumentWriter.Write(path, targetFormat, text);
    }

    private static void VerifyConverted(string path, string targetFormat, string expectedText, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (targetFormat.Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            _ = reader.ReadToEnd();
            return;
        }

        if (targetFormat.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            PdfTextDocumentWriter.VerifyReadableText(path, expectedText);
            return;
        }

        if (targetFormat.Equals(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            var prefix = new byte[6];
            using var stream = File.OpenRead(path);
            if (stream.Read(prefix, 0, prefix.Length) != prefix.Length || prefix[0] != '{' || prefix[1] != '\\' || prefix[2] != 'r' || prefix[3] != 't' || prefix[4] != 'f')
            {
                throw new InvalidDataException("Converted RTF failed structural verification.");
            }

            return;
        }

        OfficeDocumentEditor.ValidateAppendable(path, targetFormat);
    }

    private static string ExternalPath(string path) => Artas.Core.Security.ExternalTextSanitizer.SanitizeSingleLine(path, 500);

    private sealed record ConversionPlan(string? Source, string? Target, string? TargetFormat, string? Error);
}
