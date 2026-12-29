using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;
using Artas.Execution.Search;

namespace Artas.Execution.Tools;

public abstract class SearchToolActionBase(bool wantDirectories) : TrustedFileToolAction
{
    private const int MaxResults = 30;

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetQuery(request, out _, out var error))
        {
            return Validation(ToolValidationResult.Blocked(error!));
        }

        var roots = ResolveRoots(request);
        return Validation(roots.Count == 0
            ? ToolValidationResult.Blocked("Существующая папка для поиска не найдена.")
            : ToolValidationResult.Allowed(string.Join("; ", roots)));
    }

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetQuery(request, out var query, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        var roots = ResolveRoots(request);
        if (roots.Count == 0)
        {
            return ToolExecutionResult.Blocked("Существующая папка для поиска не найдена.");
        }

        var result = await Task.Run(
            () => BoundedFileSearcher.Search(roots, query!, wantDirectories, MaxResults, cancellationToken, request.Origin == ToolExecutionOrigin.DirectUser ? 100_000 : null, request.Origin == ToolExecutionOrigin.DirectUser ? TimeSpan.FromSeconds(8) : null),
            cancellationToken).ConfigureAwait(false);
        var subject = wantDirectories ? "папок" : "файлов";
        var lines = new List<string>
        {
            result.Hits.Count == 0
                ? $"Подходящие элементы в ограниченном локальном сканировании не найдены."
                : $"Найдено совпадений: {result.Hits.Count}; проверено элементов: {result.ScannedEntries}.",
        };
        var number = 0;
        foreach (var hit in result.Hits)
        {
            lines.Add($"{++number}. " + ExternalTextSanitizer.SanitizeSingleLine(hit, 1000));
        }

        if (number > 0) lines.Add("Скажите «открой первый» или укажите номер результата.");
        if (result.Truncated)
        {
            lines.Add("Сканирование ограничено по времени/числу элементов и может быть неполным.");
        }

        if (result.SkippedEntries != 0)
        {
            lines.Add($"Пропущено защищённых, связанных или недоступных элементов: {result.SkippedEntries}.");
        }

        return ToolExecutionResult.Success(lines[0], string.Join('\n', lines.Skip(1))) with { OutputPaths = result.Hits, OutputIsComplete = !result.Truncated };
    }

    protected static bool TryGetQuery(ToolExecutionRequest request, out string? query, out string? error)
    {
        query = null;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("query", out var value) || value is not string text || string.IsNullOrWhiteSpace(text))
        {
            error = "Search query is empty.";
            return false;
        }

        text = text.Trim();
        if (text.Length is < 2 or > 200 || text.Any(char.IsControl))
        {
            error = "Search query must be 2–200 visible characters.";
            return false;
        }

        query = text;
        return true;
    }

    internal static List<string> ResolveRoots(ToolExecutionRequest request)
    {
        var folder = OptionalString(request, "folder").Trim();
        if (request.TrustedRoot?.OperatorFolders is { } folders)
        {
            if (folder.Length == 0) return folders.Where(Directory.Exists).ToList();
            var location = ResolveUserPath(request, folder, mustExist: true);
            if (!Directory.Exists(location)) throw new ArtasException(ArtasErrorCode.InvalidInput, "Папка не найдена.");
            return [location];
        }
        if (folder.Length != 0)
        {
            string candidate;
            if (KnownUserFolders.TryResolveAliasedPath(folder, out var knownPath) && knownPath is not null)
            {
                candidate = knownPath;
                SensitivePathGuard.EnsureNotSensitive(candidate);
            }
            else
            {
                candidate = ResolveUserPath(request, folder, mustExist: true, allowAnySafeAbsolute: request.Origin == ToolExecutionOrigin.DirectUser);
            }

            if (!Directory.Exists(candidate))
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "Search folder does not exist.", candidate);
            }

            return [candidate];
        }

        var roots = new List<string>(3);
        foreach (var key in new[] { "desktop", "documents", "downloads" })
        {
            if (!KnownUserFolders.TryResolveKnownFolder(key, out var unresolvedPath) || unresolvedPath is null)
            {
                continue;
            }

            var path = PathLinkResolver.ResolveExistingLinks(unresolvedPath);
            if (path is null || !Directory.Exists(path) || SensitivePathGuard.GetReason(path) is not null)
            {
                continue;
            }

            if (!roots.Any(existing => TrustedRoot.PathsEqual(existing, path)))
            {
                roots.Add(path);
            }
        }

        for (var index = roots.Count - 1; index >= 0; index--)
        {
            if (roots.Any(other => !TrustedRoot.PathsEqual(other, roots[index]) && IsSameOrInside(other, roots[index])))
            {
                roots.RemoveAt(index);
            }
        }

        return roots;
    }

    private static bool IsSameOrInside(string parent, string candidate)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
