using Artas.Core.SystemStatus;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class GetBatteryStatusToolAction(ISystemStatusProvider provider) : IToolAction
{
    public ToolDefinition Definition { get; } = new("get_battery_status", "Get detected battery charge and power state.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var battery = provider.GetBatteryStatus();
        const string unavailableDetail = "Батарея не найдена или текущая система не отдаёт её состояние.";
        if (battery is null)
        {
            return Task.FromResult(ToolExecutionResult.Success("Состояние батареи проверено.", unavailableDetail) with { OutputText = unavailableDetail });
        }

        var state = battery.Status.Equals("Charging", StringComparison.OrdinalIgnoreCase) ? "заряжается" : battery.Status.Equals("Discharging", StringComparison.OrdinalIgnoreCase) ? "разряжается" : battery.Status;
        var detail = $"Заряд батареи: {battery.Percent}%, {state}";
        return Task.FromResult(ToolExecutionResult.Success(detail, detail) with { OutputText = detail });
    }
}
