namespace Artas.Core.Tools;

public interface IToolDispatcher
{
    Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    ToolDefinition? FindDefinition(string toolName);
}
