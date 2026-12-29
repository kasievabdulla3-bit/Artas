using Artas.Core.Files;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class AppendFileToolAction(ISafeTextFileStore files) : TrustedFileToolAction
{
    private static readonly HashSet<string> TextSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".py", ".js", ".ts", ".html", ".css", ".ini", ".cfg", ".toml",
    };

    public override ToolDefinition Definition { get; } = new("append_file", "Append UTF-8 text or DOCX/XLSX/PPTX content without overwriting existing content.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, relativePath) = ResolveTextFileScope(request, RequiredString(request, "path"));
        var fullPath = SafePathResolver.ResolveWithin(root, relativePath);
        EnsureNotRoot(root, fullPath);
        if (Directory.Exists(fullPath))
        {
            return ToolValidationResult.Blocked("Cannot append text to a directory.", fullPath);
        }

        var suffix = Path.GetExtension(fullPath);
        var isOfficeDocument = OfficeDocumentEditor.IsOfficeDocument(suffix);
        if (!TextSuffixes.Contains(suffix) && !isOfficeDocument)
        {
            return ToolValidationResult.Blocked("Appending is limited to UTF-8 text/source and supported Office Open XML formats so binary files cannot be corrupted.", fullPath);
        }

        if (!File.Exists(fullPath))
        {
            if (request.Origin == ToolExecutionOrigin.AutonomousPlan && request.StepOutputTextArguments?.Contains("content", StringComparer.Ordinal) == true)
            {
                var content = OptionalString(request, "content");
                var byteCount = System.Text.Encoding.UTF8.GetByteCount(content);
                return ToolValidationResult.RequiresConfirmation(
                    "New file will be created with exact runtime output text (" + byteCount + " byte(s)); approval is bound to the exact resolved text. " + StepOutputTextConfirmation.Describe(content),
                    fullPath,
                    OperationFingerprint(MissingTargetFingerprint(fullPath), fullPath, content),
                    new ToolConfirmationFacts(fullPath, [fullPath], 1, byteCount, false, true, "Будет создан новый файл с точным runtime-текстом из предыдущего шага.", "Отмена не создаёт файл."));
            }

            return request.Approval is null
                ? ToolValidationResult.Allowed(fullPath)
                : ToolValidationResult.Blocked("Target disappeared or changed after confirmation; nothing was written.", fullPath);
        }

        if (isOfficeDocument)
        {
            await Task.Run(() => OfficeDocumentEditor.ValidateAppendable(fullPath, suffix), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await files.ReadAsync(root, relativePath, MaxTextBytes, cancellationToken).ConfigureAwait(false);
        }

        var contentToAppend = OptionalString(request, "content");
        var explanation = "Existing file content will be modified atomically after confirmation.";
        if (request.Origin == ToolExecutionOrigin.AutonomousPlan && request.StepOutputTextArguments?.Contains("content", StringComparer.Ordinal) == true)
        {
            explanation = "Existing file will be appended with exact runtime output text; approval is bound to the exact resolved text. " + StepOutputTextConfirmation.Describe(contentToAppend);
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed(fullPath);
        }

        return ToolValidationResult.RequiresConfirmation(explanation, fullPath, OperationFingerprint(ExistingFileFingerprint(fullPath), fullPath, contentToAppend));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, path) = ResolveTextFileScope(request, RequiredString(request, "path"));
        var fullPath = SafePathResolver.ResolveWithin(root, path);
        var content = OptionalString(request, "content");
        var suffix = Path.GetExtension(fullPath);
        var isOfficeDocument = OfficeDocumentEditor.IsOfficeDocument(suffix);
        if (!TextSuffixes.Contains(suffix) && !isOfficeDocument)
        {
            return ToolExecutionResult.Blocked("Appending is limited to UTF-8 text/source and supported Office Open XML formats so binary files cannot be corrupted.", fullPath);
        }

        if (!File.Exists(fullPath))
        {
            if (isOfficeDocument)
            {
                await CreateOfficeDocumentAsync(fullPath, suffix, content, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await files.WriteAtomicallyAsync(root, path, content, MaxTextBytes, null, null, false, cancellationToken).ConfigureAwait(false);
            }

            return ToolExecutionResult.Success($"Файл создан — {fullPath}");
        }

        if (isOfficeDocument)
        {
            await Task.Run(() => OfficeDocumentEditor.AppendTextAtomically(root, path, suffix, content, cancellationToken), cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success($"Документ дополнен — {fullPath}");
        }

        var snapshot = await files.ReadAsync(root, path, MaxTextBytes, cancellationToken).ConfigureAwait(false);
        var separator = snapshot.Text.Length > 0 ? "\n" : string.Empty;
        await files.WriteAtomicallyAsync(root, path, snapshot.Text + separator + content, MaxTextBytes, snapshot.Length, snapshot.LastWriteTimeUtc, true, cancellationToken).ConfigureAwait(false);
        return ToolExecutionResult.Success($"Текст добавлен — {fullPath}");
    }

    private static async Task CreateOfficeDocumentAsync(string fullPath, string suffix, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await Task.Run(() => OfficeDocumentWriter.Write(tempPath, suffix, content), cancellationToken).ConfigureAwait(false);
            if (File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                throw new Artas.Core.Errors.ArtasException(Artas.Core.Errors.ArtasErrorCode.FileConflict, "Target appeared while writing; overwrite was forbidden.", fullPath);
            }

            File.Move(tempPath, fullPath, overwrite: false);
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
