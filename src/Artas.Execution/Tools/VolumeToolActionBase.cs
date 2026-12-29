using Artas.Core.Audio;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public abstract class VolumeToolActionBase(IVolumeController controller) : IToolAction
{
        protected IVolumeController Controller { get; } = controller;

    public abstract ToolDefinition Definition { get; }

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!Controller.IsAvailable(out var reason))
        {
            return Task.FromResult(ToolValidationResult.Blocked(reason ?? "Volume control is unavailable on this platform."));
        }

        return Task.FromResult(ToolValidationResult.Allowed());
    }

    public abstract Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken);

    protected static int RequiredInt(ToolExecutionRequest request, string name)
    {
        if (!request.Intent.Arguments.TryGetValue(name, out var value) || value is not int number)
        {
            throw new ArgumentException($"Volume action is missing integer argument '{name}'.");
        }

        return number;
    }

    protected static ToolExecutionResult Failure(Exception exception) => exception switch
    {
        TimeoutException => ToolExecutionResult.Failed("Volume backend timed out; no hidden retry was performed."),
        InvalidOperationException or InvalidDataException => ToolExecutionResult.Failed(exception.Message),
        _ => ToolExecutionResult.Failed("Volume operation failed safely."),
    };

    protected static string Describe(VolumeSnapshot snapshot) =>
        $"Volume: {snapshot.Percent}%{(snapshot.Muted ? " (muted)" : string.Empty)}\nBackend: {snapshot.Backend}";
}
