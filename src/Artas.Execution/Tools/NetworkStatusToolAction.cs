using Artas.Core.SystemStatus;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed class NetworkStatusToolAction(INetworkStatusProbe probe) : IToolAction
{
    public ToolDefinition Definition { get; } = new("network_status", "Check network interface and HTTPS connectivity.", ToolRiskLevel.ReadOnly, true, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ToolValidationResult.Allowed());

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        var status = await probe.ProbeAsync(cancellationToken).ConfigureAwait(false);
        var reachability = status.HttpReachable switch
        {
            true => "доступен",
            false => "недоступен",
            _ => "не проверялся",
        };
        var latency = status.LatencyMilliseconds is { } value ? $"\nЗадержка HTTPS: {value} мс" : string.Empty;
        var local = status.LocalIPv4Addresses is { Count: > 0 } localAddresses ? string.Join(", ", localAddresses) : "не найден";
        var external = status.ExternalIPv4Address ?? "не определён";
        var summary = status.ExternalIPv4Address is null ? "Сеть проверена." : "Внешний IP: " + status.ExternalIPv4Address;
        var detail = $"Внешний IP: {external}\nЛокальный IPv4: {local}\nСетевой интерфейс: {(status.NetworkInterfaceAvailable ? "доступен" : "недоступен")}\nHTTPS: {reachability}{latency}\n{status.Detail}";
        return ToolExecutionResult.Success(summary, detail) with { OutputText = detail };
    }
}
