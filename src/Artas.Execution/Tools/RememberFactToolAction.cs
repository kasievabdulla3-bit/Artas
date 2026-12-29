using Artas.Core.Errors;
using Artas.Core.Memory;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class RememberFactToolAction(ILocalMemoryStore memory) : IToolAction
{
    public ToolDefinition Definition { get; } = new("remember_fact", "Store one explicit user-approved local memory fact.", ToolRiskLevel.LocalMutation, false, true, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        _ = RequiredString(request, "key");
        _ = RequiredString(request, "value");
        return Task.FromResult(ToolValidationResult.Allowed());
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = RequiredString(request, "key");
        var value = RequiredString(request, "value");
        if (!memory.RememberFact(key, value))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Факт не сохранён: ключ или значение пустые после защитной очистки, файл памяти повреждён или достигнут лимит 500 фактов. Повреждённая память не перезаписывается автоматически.");
        }

        return Task.FromResult(ToolExecutionResult.Success("Факт сохранён в локальной памяти.", "Факт сохранён локально. Если в нём были секретоподобные фрагменты, они скрыты перед записью; память можно посмотреть командой «что ты помнишь»."));
    }

    private static string RequiredString(ToolExecutionRequest request, string name)
    {
        if (!request.Intent.Arguments.TryGetValue(name, out var value) || value is not string text || string.IsNullOrWhiteSpace(text))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, $"Memory action is missing required argument '{name}'.");
        }

        return text;
    }
}
