using Artas.Core.Errors;
using Artas.Core.Security;

namespace Artas.Core.Tools;

public sealed class ToolDispatcher : IToolDispatcher
{
    private readonly Dictionary<string, IToolAction> _actions;

    public ToolDispatcher(IEnumerable<IToolAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var map = new Dictionary<string, IToolAction>(StringComparer.Ordinal);
        foreach (var action in actions)
        {
            if (!map.TryAdd(action.Definition.Name, action))
            {
                throw new ArgumentException($"Duplicate tool action '{action.Definition.Name}'.", nameof(actions));
            }
        }

        _actions = map;
    }

    public ToolDefinition? FindDefinition(string toolName) =>
        !string.IsNullOrWhiteSpace(toolName) && _actions.TryGetValue(toolName, out var action)
            ? action.Definition
            : null;

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }

        if (!_actions.TryGetValue(request.Intent.Tool, out var action))
        {
            return ToolExecutionResult.Blocked($"No registered executor exists for tool '{request.Intent.Tool}'.");
        }

        ToolValidationResult validation;
        try
        {
            validation = await action.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (ArtasException ex)
        {
            return ToolExecutionResult.Blocked(Redact(ex.UserMessage), RedactNullable(ex.TechnicalDetails));
        }
        catch (Exception ex) when (IsExpectedOperationalException(ex))
        {
            return ToolExecutionResult.Blocked("Проверка операции завершилась безопасной ошибкой.", Redact(ex.Message));
        }

        if (validation.Status == ToolValidationStatus.Blocked)
        {
            var blocked = ToolExecutionResult.Blocked(validation.Explanation, validation.ExactTarget);
            return validation.AllowsRecoveryPlanning ? blocked with { AllowsRecoveryPlanning = true } : blocked;
        }

        if (validation.Status == ToolValidationStatus.RequiresConfirmation && !ApprovalMatches(request, validation))
        {
            return ToolExecutionResult.ConfirmationRequired(validation.Explanation, validation.ExactTarget, validation.ApprovalFingerprint, validation.ConfirmationFacts);
        }

        try
        {
            return await action.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (ArtasException ex)
        {
            return ToolExecutionResult.Failed(Redact(ex.UserMessage), RedactNullable(ex.TechnicalDetails));
        }
        catch (Exception ex) when (IsExpectedOperationalException(ex))
        {
            return ToolExecutionResult.Failed("Операция завершилась безопасной ошибкой.", Redact(ex.Message));
        }
    }

    private static bool IsExpectedOperationalException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or DllNotFoundException or EntryPointNotFoundException;

    private static bool ApprovalMatches(ToolExecutionRequest request, ToolValidationResult validation) =>
        validation.ExactTarget is not null
        && request.Approval is not null
        && string.Equals(request.Approval.Tool, request.Intent.Tool, StringComparison.Ordinal)
        && validation.ApprovalFingerprint is not null
        && string.Equals(request.Approval.ApprovalFingerprint, validation.ApprovalFingerprint, StringComparison.Ordinal);

    private static string Redact(string text) => SecretTextRedactor.Redact(text);

    private static string? RedactNullable(string? text) => text is null ? null : SecretTextRedactor.Redact(text);
}
