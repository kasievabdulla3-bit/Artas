using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SearchFoldersToolAction() : SearchToolActionBase(wantDirectories: true)
{
    public override ToolDefinition Definition { get; } = new("search_folders", "Find folders by name in bounded local user/project folders without following links.", ToolRiskLevel.ReadOnly, false, false, false);
}
