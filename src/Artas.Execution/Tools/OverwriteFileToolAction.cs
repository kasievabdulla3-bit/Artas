using System.Security.Cryptography;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class OverwriteFileToolAction : TrustedFileToolAction
{
    private static readonly HashSet<string> TextSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".log", ".xml", ".yaml", ".yml", ".ini",
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false, true);

    public override ToolDefinition Definition { get; } = new("overwrite_file", "Overwrite or clear one existing user text file after exact confirmation; the previous content is not preserved.", ToolRiskLevel.Destructive, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveTarget(request, out var error);
        if (fullPath is null)
        {
            return Validation(ToolValidationResult.Blocked(error!, string.Empty));
        }

        var content = OptionalString(request, "content");
        var byteCount = Utf8NoBom.GetByteCount(content);
        if (byteCount > MaxTextBytes)
        {
            return Validation(ToolValidationResult.Blocked("Новое содержимое слишком большое для быстрой перезаписи файла.", fullPath));
        }

        var fingerprint = Fingerprint(fullPath, content);
        return Validation(ToolValidationResult.RequiresConfirmation(
            content.Length == 0
                ? "Текущее содержимое файла будет полностью очищено; прежний текст не сохраняется этой операцией."
                : "Текущее содержимое файла будет полностью заменено; прежний текст не сохраняется этой операцией.",
            fullPath,
            fingerprint,
            new ToolConfirmationFacts(fullPath, [fullPath], 1, byteCount, true, true, "Перезапись необратимо заменит текущее содержимое файла.", "Отмена не меняет файл.")));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveTarget(request, out var error);
        if (fullPath is null)
        {
            return ToolExecutionResult.Blocked(error!);
        }

        var content = OptionalString(request, "content");
        if (Utf8NoBom.GetByteCount(content) > MaxTextBytes)
        {
            return ToolExecutionResult.Blocked("Новое содержимое слишком большое для быстрой перезаписи файла.", fullPath);
        }

        var fingerprint = Fingerprint(fullPath, content);
        if (request.Approval is null || !string.Equals(request.Approval.ApprovalFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return ToolExecutionResult.ConfirmationRequired(
                "Текущее содержимое файла будет полностью заменено; прежний текст не сохраняется этой операцией.",
                fullPath,
                fingerprint);
        }

        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (directory is null)
            {
                return ToolExecutionResult.Blocked("У целевого файла нет родительской папки.", fullPath);
            }

            var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(tempPath, content, Utf8NoBom, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, fullPath, overwrite: true);
                return ToolExecutionResult.Success(content.Length == 0
                    ? $"Файл очищен: {fullPath}"
                    : $"Файл перезаписан: {fullPath}");
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ToolExecutionResult.Failed("Не удалось перезаписать файл.", ex.Message);
        }
    }

    private static string? ResolveTarget(ToolExecutionRequest request, out string? error)
    {
        error = null;
        string fullPath;
        try
        {
            fullPath = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true, allowAnySafeAbsolute: request.Origin == ToolExecutionOrigin.DirectUser);
        }
        catch (Exception ex) when (ex is ArtasException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error = "Файл не существует или находится вне разрешённой пользовательской области.";
            return null;
        }

        if (!File.Exists(fullPath))
        {
            error = "Это не существующий текстовый файл.";
            return null;
        }

        if (!TextSuffixes.Contains(Path.GetExtension(fullPath)))
        {
            error = "Быстрая перезапись поддерживает только обычные текстовые файлы: txt, md, csv, json, log, xml, yaml, ini.";
            return null;
        }

        return fullPath;
    }

    private static string Fingerprint(string path, string content)
    {
        var info = new FileInfo(path);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("overwrite_file|" + Path.GetFullPath(path) + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks + "|" + content)));
    }
}
