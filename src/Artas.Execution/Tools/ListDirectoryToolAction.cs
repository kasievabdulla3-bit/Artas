using Artas.Core.Paths;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ListDirectoryToolAction : TrustedFileToolAction
{
    public override ToolDefinition Definition { get; } = new("list_directory", "List a bounded directory inside the trusted project root.", ToolRiskLevel.ReadOnly, false, true, false);

    public override Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true);
        return Validation(Directory.Exists(fullPath)
            ? ToolValidationResult.Allowed(fullPath)
            : ToolValidationResult.Blocked("Ожидалась существующая папка.", fullPath));
    }

    public override Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var fullPath = ResolveUserPath(request, RequiredString(request, "path"), mustExist: true);
        var entries = Directory.EnumerateFileSystemEntries(fullPath)
            .Select(path => new { Name = Path.GetFileName(path), IsDirectory = Directory.Exists(path) })
            .OrderByDescending(x => x.IsDirectory)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Take(120)
            .Select(x => x.IsDirectory ? $"[dir] {x.Name}" : $"[file] {x.Name}");
        return Result(ToolExecutionResult.Success($"Содержимое папки: {fullPath}", string.Join('\n', entries)));
    }
}
