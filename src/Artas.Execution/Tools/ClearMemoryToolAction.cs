using Artas.Core.Errors;
using Artas.Core.Memory;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ClearMemoryToolAction(ILocalMemoryStore memory) : IToolAction
{
    public ToolDefinition Definition { get; } = new("clear_memory", "Delete all inspectable local memory facts and task metadata after exact confirmation.", ToolRiskLevel.Destructive, false, true, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var snapshot = memory.Load();
        if (!snapshot.IsCorrupt && snapshot.Facts.Count == 0 && snapshot.Tasks.Count == 0)
        {
            return Task.FromResult(ToolValidationResult.Allowed());
        }

        var message = snapshot.IsCorrupt
            ? "Очистить повреждённый файл локальной памяти после создания резервной копии со скрытыми секретами. Действие необратимо."
            : $"Удалить всю локальную память: фактов {snapshot.Facts.Count}, записей задач {snapshot.Tasks.Count}. Действие необратимо.";
        return Task.FromResult(ToolValidationResult.RequiresConfirmation(
            message,
            "local-memory",
            LocalMemoryFingerprint.ForSnapshot(snapshot), new ToolConfirmationFacts("local-memory", null, snapshot.IsCorrupt ? null : snapshot.Facts.Count + snapshot.Tasks.Count, null, true, false, snapshot.IsCorrupt ? "Повреждённая локальная память будет заменена пустым состоянием; перед этим Artas создаст резервную копию со скрытыми секретами." : "Локальная память будет удалена и больше не будет использоваться как контекст.", "Отмена не изменяет память.")));
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = memory.Load();
        if (!snapshot.IsCorrupt && snapshot.Facts.Count == 0 && snapshot.Tasks.Count == 0)
        {
            return Task.FromResult(ToolExecutionResult.Success("Локальная память уже пуста."));
        }

        if (!string.Equals(LocalMemoryFingerprint.ForSnapshot(snapshot), request.Approval?.ApprovalFingerprint, StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Память изменилась после подтверждения; очистка не выполнялась.");
        }

        if (!memory.Clear(snapshot))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Память изменилась после подтверждения; очистка не выполнялась.");
        }

        var removed = snapshot.Facts.Count + snapshot.Tasks.Count;
        var result = snapshot.IsCorrupt
            ? "Повреждённая локальная память очищена; резервная копия со скрытыми секретами сохранена рядом с файлом памяти."
            : $"Локальная память очищена: удалено записей {removed}.";
        return Task.FromResult(ToolExecutionResult.Success(result));
    }
}
