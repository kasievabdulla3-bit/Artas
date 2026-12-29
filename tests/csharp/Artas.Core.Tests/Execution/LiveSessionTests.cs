using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Execution;

public sealed class LiveSessionTests
{
    [Fact]
    public async Task TimedLiveDoesNotExtendAndExitCancelsWork()
    {
        using var session = new LiveControlModeState();
        var tool = new SetLiveModeToolAction(session);
        var intent = Assert.Single(DeterministicRouter.Match("управляй мышью на 30 секунд")!);
        var request = new ToolExecutionRequest(intent, null, null);
        await tool.ExecuteAsync(request, CancellationToken.None);
        var deadline = session.EnabledUntilUtc;
        Assert.InRange(deadline!.Value - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(30));
        var active = session.Acquire();
        Assert.Equal(deadline, session.EnabledUntilUtc);
        Assert.False(active.IsCancellationRequested);
        session.Disable();
        Assert.True(active.IsCancellationRequested);
        Assert.False(session.IsEnabled);
    }

    [Fact]
    public void StartingAnotherSessionCancelsOldInputOnly()
    {
        using var session = new LiveControlModeState();
        session.Enable();
        var old = session.Acquire();
        session.Enable(15);
        Assert.True(old.IsCancellationRequested);
        Assert.False(session.Acquire().IsCancellationRequested);
        session.Disable();
        Assert.True(session.Acquire().IsCancellationRequested);
    }
}
