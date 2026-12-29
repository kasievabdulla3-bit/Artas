using Artas.Core.Routing;
using Artas.Core.SystemStatus;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SystemToolTests
{
    private readonly ToolDispatcher _dispatcher = new([
        new GetDateTimeToolAction(),
        new GetSystemInfoToolAction(new FakeSystemStatusProvider()),
        new GetBatteryStatusToolAction(new FakeSystemStatusProvider()),
        new ListProcessesToolAction(new FakeSystemStatusProvider()),
        new NetworkStatusToolAction(new FakeNetworkStatusProbe()),
    ]);

    [Fact]
    public async Task SystemInfoUsesProviderWithoutRequiringTrustedRoot()
    {
        var result = await ExecuteAsync("get_system_info");

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Test OS", result.UserFacingDetail);
        Assert.Contains("16", result.UserFacingDetail);
    }

    [Fact]
    public async Task BatteryStatusIsTruthfulWhenUnavailable()
    {
        var result = await ExecuteAsync("get_battery_status");

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Батарея не найдена", result.UserFacingDetail);
        Assert.Equal(result.UserFacingDetail, result.OutputText);
    }

    [Fact]
    public async Task ProcessListIsSortedAndLimited()
    {
        var result = await ExecuteAsync("list_processes", new Dictionary<string, object?> { ["limit"] = 2 });

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var lines = result.UserFacingDetail!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("large", lines[0]);
        Assert.Contains("small", lines[1]);
    }

    [Fact]
    public async Task NetworkStatusReportsProbeOutcome()
    {
        var result = await ExecuteAsync("network_status");

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("доступен", result.UserFacingDetail);
        Assert.Contains("123 мс", result.UserFacingDetail);
        Assert.Contains("203.0.113.10", result.UserFacingDetail);
    }

    [Fact]
    public async Task DateTimeReturnsRequestedKind()
    {
        var result = await ExecuteAsync("get_datetime", new Dictionary<string, object?> { ["kind"] = "tomorrow" });

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains(DateTimeOffset.Now.AddDays(1).ToString("dd", System.Globalization.CultureInfo.InvariantCulture), result.UserFacingDetail);
    }

    private Task<ToolExecutionResult> ExecuteAsync(string tool, IReadOnlyDictionary<string, object?>? arguments = null) =>
        _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent(tool, arguments ?? new Dictionary<string, object?>(), .95), null, null), CancellationToken.None);

    private sealed class FakeSystemStatusProvider : ISystemStatusProvider
    {
        public SystemInfoSnapshot GetSystemInfo() => new("Test OS", "X64", "test-machine", 16, 8L * 1024 * 1024 * 1024);

        public BatterySnapshot? GetBatteryStatus() => null;

        public IReadOnlyList<ProcessSnapshot> GetTopProcessesByMemory(int limit) =>
            new[] { new ProcessSnapshot(2, "large", 200 * 1024 * 1024), new ProcessSnapshot(1, "small", 100 * 1024 * 1024) }.Take(limit).ToArray();
    }

    private sealed class FakeNetworkStatusProbe : INetworkStatusProbe
    {
        public Task<NetworkStatusSnapshot> ProbeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new NetworkStatusSnapshot(true, true, 123, "test probe", ["192.168.1.20"], "203.0.113.10"));
    }
}
