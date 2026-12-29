using Artas.Core.Audio;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.SystemStatus;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class VolumeToolTests
{
    [Fact]
    public void WindowsCoreAudioInterfaceUsesOfficialEndpointVolumeGuid()
    {
        var nested = typeof(WindowsVolumeController).GetNestedType("IAudioEndpointVolumeMembers", System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(nested);
        Assert.Equal(Guid.Parse("5cdf2c82-841e-4546-9722-0cf74078229a"), nested.GUID);
    }

    [Fact]
    public async Task GetVolumeReturnsTruthfulStateWithoutTrustedRoot()
    {
        var controller = new FakeVolumeController(new VolumeSnapshot(42, true, "fake"));
        var result = await new GetVolumeToolAction(controller).ExecuteAsync(Request("get_volume"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("42%", result.UserFacingDetail);
        Assert.Contains("muted", result.UserFacingDetail);
    }

    [Fact]
    public async Task ChangeVolumeClampsToSafeRange()
    {
        var controller = new FakeVolumeController(new VolumeSnapshot(40, false, "fake"));
        var action = new ChangeVolumeToolAction(controller);

        var result = await action.ExecuteAsync(Request("change_volume", new Dictionary<string, object?> { ["delta"] = -70 }), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(0, controller.LastSetLevel);
    }

    [Fact]
    public async Task SetVolumeClampsAbsoluteInputBeforeCallingBackend()
    {
        var controller = new FakeVolumeController(new VolumeSnapshot(40, false, "fake"));

        await new SetVolumeToolAction(controller).ExecuteAsync(Request("set_volume", new Dictionary<string, object?> { ["level"] = 140 }), CancellationToken.None);

        Assert.Equal(100, controller.LastSetLevel);
    }

    [Fact]
    public async Task UnavailableBackendIsBlockedBeforeExecution()
    {
        var controller = new FakeVolumeController(new VolumeSnapshot(40, false, "fake"), available: false);

        var validation = await new GetVolumeToolAction(controller).ValidateAsync(Request("get_volume"), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
        Assert.Contains("unavailable", validation.Explanation);
    }

    private static ToolExecutionRequest Request(string tool, IReadOnlyDictionary<string, object?>? args = null) =>
        new(new FastIntent(tool, args ?? new Dictionary<string, object?>(), 1.0), null, null);

    private sealed class FakeVolumeController(VolumeSnapshot snapshot, bool available = true) : IVolumeController
    {
        public int? LastSetLevel { get; private set; }

        public bool IsAvailable(out string? unavailableReason)
        {
            unavailableReason = available ? null : "backend unavailable";
            return available;
        }

        public Task<VolumeSnapshot> GetVolumeAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot);

        public Task<VolumeSnapshot> SetVolumeAsync(int percent, CancellationToken cancellationToken)
        {
            LastSetLevel = percent;
            return Task.FromResult(snapshot with { Percent = percent });
        }

        public Task<VolumeSnapshot> UnmuteAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot with { Muted = false });
    }
}
