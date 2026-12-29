using System.Globalization;
using System.Text;
using Artas.Core.SystemStatus;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ListProcessesToolAction(ISystemStatusProvider provider) : IToolAction
{
    public ToolDefinition Definition { get; } = new("list_processes", "List top local processes by private memory usage.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var limit = request.Intent.Arguments.TryGetValue("limit", out var value) && value is int number ? number : 10;
        var processes = provider.GetTopProcessesByMemory(limit);
        var output = new StringBuilder();
        for (var index = 0; index < processes.Count; index++)
        {
            var process = processes[index];
            output.AppendLine(CultureInfo.InvariantCulture, $"{index + 1}. {process.Name} (PID {process.Id}) — {process.MemoryBytes / 1024.0 / 1024:0.0} МБ");
        }

        return Task.FromResult(ToolExecutionResult.Success("Список процессов получен.", output.ToString().TrimEnd()) with { OutputText = output.ToString().TrimEnd() });
    }
}
