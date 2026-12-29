using Artas.Core.Audio;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class UnmuteVolumeToolAction(IVolumeController controller) : VolumeToolActionBase(controller)
{
    public override ToolDefinition Definition { get; } = new("unmute_volume", "Unmute the default output device.", ToolRiskLevel.LocalMutation, false, false, false);

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await Controller.UnmuteAsync(cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success("Output unmuted.", Describe(snapshot));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or InvalidDataException)
        {
            return Failure(ex);
        }
    }
}
