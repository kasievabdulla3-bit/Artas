using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class CreateFileToolAction : TrustedFileToolAction
{
    private static readonly HashSet<string> HardBlockedSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".com", ".scr", ".lnk", ".url", ".hta", ".msc", ".cpl", ".rdp",
    };

    private static readonly HashSet<string> ConfirmationSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".sh", ".py", ".pyw", ".js", ".pl", ".rb", ".php", ".lua", ".vbs", ".vbe", ".jse", ".wsf", ".wsh", ".reg", ".html", ".htm", ".svg",
    };

    private static readonly HashSet<string> UnsupportedContainerSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".xls", ".ppt", ".rtf", ".odt", ".ods", ".odp",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".ico",
        ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v",
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false, true);

    public override ToolDefinition Definition { get; } = new("create_file", "Create a UTF-8 text file or a real DOCX/XLSX/PPTX/PDF document in the selected project or a known user folder; relative commands default to Desktop.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"));
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            EnsureNotRoot(request.TrustedRoot, fullPath);
        }

        if (Directory.Exists(fullPath))
        {
            return Validation(ToolValidationResult.Blocked("Target already exists as a folder.", fullPath) with { AllowsRecoveryPlanning = true });
        }

        if (File.Exists(fullPath))
        {
            if (OptionalString(request, "content").Length == 0)
            {
                return Validation(ToolValidationResult.Allowed(fullPath));
            }

            return Validation(ToolValidationResult.Blocked("Цель уже существует; перезапись запрещена.", fullPath) with { AllowsRecoveryPlanning = true });
        }

        var suffix = Path.GetExtension(fullPath);
        if (HardBlockedSuffixes.Contains(suffix))
        {
            return Validation(ToolValidationResult.Blocked("Binary executables, shortcuts and shell association artifacts cannot be created by the text file tool.", fullPath));
        }

        if (UnsupportedContainerSuffixes.Contains(suffix))
        {
            return Validation(ToolValidationResult.Blocked("This extension requires a real binary/document encoder; creating plain text with that extension is forbidden.", fullPath));
        }

        var fingerprint = OperationFingerprint(MissingTargetFingerprint(fullPath), fullPath, OptionalString(request, "content"));
        if (ConfirmationSuffixes.Contains(suffix) && request.Origin == ToolExecutionOrigin.AutonomousPlan)
        {
            return Validation(ToolValidationResult.RequiresConfirmation("This file can execute or render active content when opened.", fullPath, fingerprint));
        }

        if (request.Origin == ToolExecutionOrigin.AutonomousPlan && request.StepOutputTextArguments?.Contains("content", StringComparer.Ordinal) == true)
        {
            var byteCount = Utf8NoBom.GetByteCount(OptionalString(request, "content"));
            return Validation(ToolValidationResult.RequiresConfirmation(
                "New file will be created with exact runtime output text (" + byteCount + " byte(s)); approval is bound to the exact resolved text. " + StepOutputTextConfirmation.Describe(OptionalString(request, "content")),
                fullPath,
                fingerprint,
                new ToolConfirmationFacts(fullPath, [fullPath], 1, byteCount, false, true, "Будет создан новый файл с точным runtime-текстом из предыдущего шага.", "Отмена не создаёт файл.")));
        }

        return Validation(ToolValidationResult.Allowed(fullPath));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"));
        if (request.TrustedRoot is not null && UserFilePathResolver.IsInside(request.TrustedRoot.FullPath, fullPath))
        {
            EnsureNotRoot(request.TrustedRoot, fullPath);
        }

        var suffix = Path.GetExtension(fullPath);
        if (HardBlockedSuffixes.Contains(suffix) || UnsupportedContainerSuffixes.Contains(suffix))
        {
            return ToolExecutionResult.Blocked("Этот тип файла нельзя создать встроенным быстрым создателем файлов.", fullPath);
        }

        var content = OptionalString(request, "content");
        if (File.Exists(fullPath) && content.Length == 0)
        {
            return ToolExecutionResult.Success($"Файл уже существует: {fullPath}");
        }

        if (Utf8NoBom.GetByteCount(content) > MaxTextBytes)
        {
            return ToolExecutionResult.Blocked("Содержимое файла слишком большое для быстрого создания файла.");
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (directory is null)
        {
            return ToolExecutionResult.Blocked("У целевого файла нет родительской папки.", fullPath);
        }

        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            if (suffix.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    await Task.Run(() => PdfTextDocumentWriter.Write(tempPath, content), cancellationToken).ConfigureAwait(false);
                    PdfTextDocumentWriter.VerifyReadableText(tempPath, content);
                }
                catch (Exception ex) when (PdfTextDocumentWriter.IsExpectedWriteOrVerificationFailure(ex))
                {
                    return ToolExecutionResult.Blocked("PDF output was rejected instead of writing missing glyphs, unsupported control text or unreadable embedded text.", ex.Message);
                }
            }
            else if (OfficeDocumentWriter.CanWrite(suffix))
            {
                await Task.Run(() => OfficeDocumentWriter.Write(tempPath, suffix, content), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await File.WriteAllTextAsync(tempPath, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                return ToolExecutionResult.Failed("Цель появилась во время записи; перезапись запрещена.", fullPath);
            }

            File.Move(tempPath, fullPath, overwrite: false);
            return ToolExecutionResult.Success($"Файл создан: {fullPath}") with { OutputPaths = [fullPath], OutputIsComplete = true };
        }
        catch (IOException ex) when (File.Exists(fullPath))
        {
            return ToolExecutionResult.Failed("Цель уже существует; перезапись запрещена.", ex.Message);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
