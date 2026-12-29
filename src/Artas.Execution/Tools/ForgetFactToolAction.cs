using Artas.Core.Errors;
using Artas.Core.Memory;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ForgetFactToolAction(ILocalMemoryStore memory) : IToolAction
{
    public ToolDefinition Definition { get; } = new("forget_fact", "Delete one exact inspectable local memory fact after confirmation.", ToolRiskLevel.Destructive, false, true, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var key = LocalMemoryText.NormalizeKey(RequiredString(request, "key"));
        if (!memory.Load().Facts.TryGetValue(key, out var fact))
        {
            return Task.FromResult(ToolValidationResult.Allowed());
        }

        return Task.FromResult(ToolValidationResult.RequiresConfirmation(
            "Удалить точный факт памяти '" + ExternalTextSanitizer.SanitizeSingleLine(fact.Key, 80) + "': " + ExternalTextSanitizer.SanitizeSingleLine(fact.Value, 180),
            fact.Key,
            LocalMemoryFingerprint.ForFact(fact), new ToolConfirmationFacts(fact.Key, null, 1, null, true, false, "Один точный факт будет удалён из локальной памяти.", "Отмена не изменяет память.")));
    }

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = LocalMemoryText.NormalizeKey(RequiredString(request, "key"));
        var snapshot = memory.Load();
        if (!snapshot.Facts.TryGetValue(key, out var fact))
        {
            return Task.FromResult(ToolExecutionResult.Success("Такого факта уже нет в локальной памяти."));
        }

        if (!string.Equals(LocalMemoryFingerprint.ForFact(fact), request.Approval?.ApprovalFingerprint, StringComparison.Ordinal))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Факт изменился после подтверждения; удаление не выполнялось.");
        }

        if (!memory.ForgetFact(fact))
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Факт изменился после подтверждения; удаление не выполнялось.");
        }

        return Task.FromResult(ToolExecutionResult.Success("Факт удалён из локальной памяти."));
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
