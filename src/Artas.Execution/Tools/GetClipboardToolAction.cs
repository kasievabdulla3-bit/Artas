using Artas.Core.Clipboard;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetClipboardToolAction(IClipboardService clipboard) : IToolAction
{
    private const int MaxReadResponseChars = 4000;

    public ToolDefinition Definition { get; } = new("get_clipboard", "Read current text clipboard content locally.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!clipboard.IsAvailable(out var reason))
        {
            return Task.FromResult(ToolValidationResult.Blocked(reason ?? "Clipboard is unavailable."));
        }

        return Task.FromResult(ToolValidationResult.Allowed());
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var text = await clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(text))
            {
                return ToolExecutionResult.Success("Clipboard is empty.") with { OutputText = string.Empty };
            }

            var shown = text.Length <= MaxReadResponseChars ? text : text[..MaxReadResponseChars] + $"\n… first {MaxReadResponseChars} chars of {text.Length} shown";
            return ToolExecutionResult.Success("Clipboard text read locally.", shown) with
            {
                OutputText = text.Length <= MaxReadResponseChars ? text : null,
            };
        }
        catch (InvalidOperationException ex)
        {
            return ToolExecutionResult.Failed(ex.Message);
        }
    }
}
