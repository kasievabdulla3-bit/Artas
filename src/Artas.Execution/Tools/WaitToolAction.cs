using System.Globalization;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class WaitToolAction : IToolAction
{
    public ToolDefinition Definition { get; } = new("wait", "Wait for a bounded number of milliseconds before the next step.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(TryReadMilliseconds(request, out _, out var error)
            ? ToolValidationResult.Allowed()
            : ToolValidationResult.Blocked(error!));

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryReadMilliseconds(request, out var milliseconds, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
        return ToolExecutionResult.Success($"Waited {milliseconds} ms.");
    }

    private static bool TryReadMilliseconds(ToolExecutionRequest request, out int milliseconds, out string? error)
    {
        milliseconds = 0;
        error = null;
        var raw = request.Intent.Arguments.TryGetValue("milliseconds", out var value) ? value?.ToString() : null;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out milliseconds) || milliseconds is < 1 or > 60000)
        {
            error = "Wait duration must be 1-60000 milliseconds.";
            return false;
        }

        return true;
    }
}
