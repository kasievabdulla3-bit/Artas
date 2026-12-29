using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SearchFilesToolAction() : SearchToolActionBase(wantDirectories: false)
{
    public override ToolDefinition Definition { get; } = new("search_files", "Find files by filename in bounded local user/project folders without following links.", ToolRiskLevel.ReadOnly, false, false, false);
}
