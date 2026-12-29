namespace Artas.Core.Tools;

public interface IToolAction
{
    ToolDefinition Definition { get; }

    Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken);
}
