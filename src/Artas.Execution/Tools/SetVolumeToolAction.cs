using Artas.Core.Audio;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class SetVolumeToolAction(IVolumeController controller) : VolumeToolActionBase(controller)
{
    public override ToolDefinition Definition { get; } = new("set_volume", "Set output volume to an absolute safe percentage.", ToolRiskLevel.LocalMutation, false, false, false);

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await Controller.SetVolumeAsync(Math.Clamp(RequiredInt(request, "level"), 0, 100), cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success("Volume set.", Describe(snapshot));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            return Failure(ex);
        }
    }
}
