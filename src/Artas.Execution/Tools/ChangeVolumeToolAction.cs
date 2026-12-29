using Artas.Core.Audio;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class ChangeVolumeToolAction(IVolumeController controller) : VolumeToolActionBase(controller)
{
    public override ToolDefinition Definition { get; } = new("change_volume", "Change output volume by a bounded relative percentage.", ToolRiskLevel.LocalMutation, false, false, false);

    public override async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var delta = Math.Clamp(RequiredInt(request, "delta"), -100, 100);
            var current = await Controller.GetVolumeAsync(cancellationToken).ConfigureAwait(false);
            var snapshot = await Controller.SetVolumeAsync(Math.Clamp(current.Percent + delta, 0, 100), cancellationToken).ConfigureAwait(false);
            return ToolExecutionResult.Success("Volume changed.", Describe(snapshot));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            return Failure(ex);
        }
    }
}
