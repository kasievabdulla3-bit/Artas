using Artas.Core.Memory;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class RecallMemoryToolAction(ILocalMemoryStore memory) : IToolAction
{
    public ToolDefinition Definition { get; } = new("recall_memory", "Show inspectable local memory facts and task metadata without network access.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = memory.Load();
        if (snapshot.IsCorrupt)
        {
            return Task.FromResult(ToolExecutionResult.Success(
                "Локальная память повреждена.",
                "Файл локальной памяти повреждён или имеет неподдерживаемый формат. Artas не считает его пустым и не перезаписывает обычными записями. Командой «очисти память» его можно заменить только после точного подтверждения; перед этим будет создана резервная копия со скрытыми секретами."));
        }

        if (snapshot.Facts.Count == 0 && snapshot.Tasks.Count == 0)
        {
            return Task.FromResult(ToolExecutionResult.Success("Локальная память пока пуста."));
        }

        var lines = new List<string>();
        if (snapshot.Facts.Count != 0)
        {
            lines.Add($"Факты ({snapshot.Facts.Count}):");
            foreach (var fact in snapshot.Facts.Values.OrderByDescending(fact => fact.SavedAt).Take(20))
            {
                lines.Add("• " + ExternalTextSanitizer.SanitizeSingleLine(fact.Key, 80) + ": " + ExternalTextSanitizer.SanitizeSingleLine(fact.Value, 180));
            }
        }

        if (snapshot.Tasks.Count != 0)
        {
            lines.Add($"Задачи ({snapshot.Tasks.Count}, показаны первые 10):");
            foreach (var task in snapshot.Tasks.Take(10))
            {
                var status = task.Success ? "успешно" : "не успешно";
                lines.Add($"• {status}: " + ExternalTextSanitizer.SanitizeSingleLine(task.Objective, 130) + $" — шагов {task.Steps}");
            }
        }

        return Task.FromResult(ToolExecutionResult.Success("Local memory retrieved.", string.Join('\n', lines)));
    }
}
