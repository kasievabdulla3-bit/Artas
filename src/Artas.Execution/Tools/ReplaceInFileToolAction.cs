using System.Text;
using Artas.Core.Files;
using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ReplaceInFileToolAction(ISafeTextFileStore files) : TrustedFileToolAction
{
    private static readonly HashSet<string> TextSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".py", ".js", ".ts", ".html", ".css", ".ini", ".cfg", ".toml",
    };

    public override ToolDefinition Definition { get; } = new("replace_in_file", "Replace exact UTF-8 or Office Open XML text atomically inside the trusted project root.", ToolRiskLevel.Destructive, false, true, false);

    public override async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, path) = ResolveTextFileScope(request, RequiredString(request, "path"), mustExist: true);
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: true);
        if (!File.Exists(fullPath))
        {
            return ToolValidationResult.Blocked("Expected an existing file, not a directory.", fullPath);
        }

        var suffix = Path.GetExtension(fullPath);
        var isOfficeDocument = OfficeDocumentEditor.IsOfficeDocument(suffix);
        if (!TextSuffixes.Contains(suffix) && !isOfficeDocument)
        {
            return ToolValidationResult.Blocked("Replacement is limited to UTF-8 text/source and supported Office Open XML formats so binary files cannot be corrupted.", fullPath);
        }

        var oldText = RequiredString(request, "old_text");
        var count = isOfficeDocument
            ? await Task.Run(() => OfficeDocumentEditor.CountReplaceableOccurrences(fullPath, suffix, oldText), cancellationToken).ConfigureAwait(false)
            : CountOccurrences((await files.ReadAsync(root, path, MaxTextBytes, cancellationToken).ConfigureAwait(false)).Text, oldText);
        if (count == 0)
        {
            return ToolValidationResult.Blocked("Exact text was not found; no replacement was staged.", fullPath);
        }

        if (request.Origin == ToolExecutionOrigin.DirectUser)
        {
            return ToolValidationResult.Allowed(fullPath);
        }

        return ToolValidationResult.RequiresConfirmation($"Exact text replacement will affect {(OptionalBoolean(request, "replace_all") ? count : 1)} occurrence(s).", fullPath, OperationFingerprint(ExistingFileFingerprint(fullPath), fullPath, oldText, OptionalString(request, "new_text"), OptionalBoolean(request, "replace_all")), new ToolConfirmationFacts(fullPath, [fullPath], OptionalBoolean(request, "replace_all") ? count : 1, null, false, true, "Точная замена изменит существующее содержимое файла.", "Отмена не изменяет файл."));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var (root, path) = ResolveTextFileScope(request, RequiredString(request, "path"), mustExist: true);
        var fullPath = SafePathResolver.ResolveWithin(root, path, mustExist: true);
        var suffix = Path.GetExtension(fullPath);
        var isOfficeDocument = OfficeDocumentEditor.IsOfficeDocument(suffix);
        if (!TextSuffixes.Contains(suffix) && !isOfficeDocument)
        {
            return ToolExecutionResult.Blocked("Replacement is limited to UTF-8 text/source and supported Office Open XML formats so binary files cannot be corrupted.");
        }

        var oldText = RequiredString(request, "old_text");
        var newText = OptionalString(request, "new_text");
        var replaceAll = OptionalBoolean(request, "replace_all");
        if (isOfficeDocument)
        {
            var officeReplaced = await Task.Run(() => OfficeDocumentEditor.ReplaceTextAtomically(root, path, suffix, oldText, newText, replaceAll, cancellationToken), cancellationToken).ConfigureAwait(false);
            return officeReplaced == 0
                ? ToolExecutionResult.Failed("Точного совпадения нет. Файл остался без изменений.")
                : ToolExecutionResult.Success($"Текст заменён. Число совпадений — {officeReplaced}.");
        }

        var snapshot = await files.ReadAsync(root, path, MaxTextBytes, cancellationToken).ConfigureAwait(false);
        var updated = ReplaceOccurrences(snapshot.Text, oldText, newText, replaceAll ? int.MaxValue : 1, out var replaced);
        if (replaced == 0)
        {
            return ToolExecutionResult.Failed("Точного совпадения нет. Файл остался без изменений.");
        }

        await files.WriteAtomicallyAsync(root, path, updated, MaxTextBytes, snapshot.Length, snapshot.LastWriteTimeUtc, true, cancellationToken).ConfigureAwait(false);
        return ToolExecutionResult.Success($"Текст заменён. Число совпадений — {replaced}.");
    }

    private static int CountOccurrences(string text, string oldText)
    {
        if (oldText.Length == 0)
        {
            return 0;
        }

        var count = 0;
        var position = 0;
        while ((position = text.IndexOf(oldText, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += oldText.Length;
        }

        return count;
    }

    private static string ReplaceOccurrences(string text, string oldText, string newText, int maximum, out int replaced, bool dryRun = false)
    {
        replaced = 0;
        if (oldText.Length == 0)
        {
            return text;
        }

        var builder = dryRun ? null : new StringBuilder(text.Length);
        var position = 0;
        while (replaced < maximum)
        {
            var index = text.IndexOf(oldText, position, StringComparison.Ordinal);
            if (index < 0)
            {
                break;
            }

            builder?.Append(text, position, index - position);
            builder?.Append(newText);
            position = index + oldText.Length;
            replaced++;
        }

        if (builder is null)
        {
            return text;
        }

        builder.Append(text, position, text.Length - position);
        return builder.ToString();
    }
}
