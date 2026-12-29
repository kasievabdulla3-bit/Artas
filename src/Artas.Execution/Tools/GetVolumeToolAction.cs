using Artas.Core.Audio;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetVolumeToolAction(IVolumeController controller) : VolumeToolActionBase(controller)
{
    public override ToolDefinition Definition { get; } = new("get_volume", "Get current output volume and mute state.", ToolRiskLevel.ReadOnly, false, false, false);

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await Controller.GetVolumeAsync(cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success("Current volume retrieved.", Describe(snapshot));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or InvalidDataException)
        {
            return Failure(ex);
        }
    }
}
