using Artas.Automation.Contracts;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class TerminateProcessToolTests
{
    [Fact]
    public async Task ExactProcessRequiresApprovalBeforeSigterm()
    {
        var process = new ProcessIdentity(1234, 99, "sleep", CurrentUserOwner, 1, "S");
        var controller = new FakeProcessController([process]);
        var action = new TerminateProcessToolAction(controller);
        var unapproved = await action.ExecuteAsync(Request("sleep", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, unapproved.Status);
        Assert.Null(controller.Terminated);

        var approved = await action.ExecuteAsync(Request("sleep", unapproved.ApprovalFingerprint, ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal(process, controller.Terminated);
    }

    [Fact]
    public async Task SameNamedProcessFamilyUsesOldestInstance()
    {
        var controller = new FakeProcessController([
            new ProcessIdentity(1235, 100, "chrome", CurrentUserOwner, 1, "S"),
            new ProcessIdentity(1234, 99, "chrome", CurrentUserOwner, 1, "S"),
        ]);
        var result = await new TerminateProcessToolAction(controller).ExecuteAsync(Request("chrome"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(1234, controller.Terminated?.Pid);
    }

    [Fact]
    public async Task AmbiguousDifferentProcessNamesAreRefused()
    {
        var controller = new FakeProcessController([
            new ProcessIdentity(1234, 99, "game-one", CurrentUserOwner, 1, "S"),
            new ProcessIdentity(1235, 100, "game-two", CurrentUserOwner, 1, "S"),
        ]);
        var result = await new TerminateProcessToolAction(controller).ExecuteAsync(Request("game"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("ambiguous", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(controller.Terminated);
    }

    [Fact]
    public async Task CriticalAndOtherUsersProcessesAreRefused()
    {
        var controller = new FakeProcessController([
            new ProcessIdentity(1, 1, "systemd", 0, 0, "S"),
            new ProcessIdentity(1234, 99, "rootapp", 0, 1, "S"),
        ]);

        Assert.Equal(ToolExecutionStatus.Blocked, (await new TerminateProcessToolAction(controller).ExecuteAsync(Request("systemd"), CancellationToken.None)).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await new TerminateProcessToolAction(controller).ExecuteAsync(Request("rootapp"), CancellationToken.None)).Status);
        Assert.Null(controller.Terminated);
    }

    [Fact]
    public async Task UnavailableProcessControlIsExplicitlyBlockedBeforeApproval()
    {
        var process = new ProcessIdentity(1234, 99, "sleep", CurrentUserOwner, 1, "S");
        var controller = new FakeProcessController([process]) { IsProcessControlAvailable = false };

        var result = await new TerminateProcessToolAction(controller).ExecuteAsync(Request("sleep"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("unavailable", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(controller.Terminated);
    }

    [Fact]
    public async Task ChangedProcessIdentityDoesNotReuseApproval()
    {
        var before = new ProcessIdentity(1234, 99, "sleep", CurrentUserOwner, 1, "S");
        var reused = new ProcessIdentity(1234, 100, "sleep", CurrentUserOwner, 1, "S");
        var controller = new FakeProcessController([before]);
        var action = new TerminateProcessToolAction(controller);
        var first = await action.ExecuteAsync(Request("sleep", origin: ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);
        controller.Processes = [reused];

        var result = await action.ExecuteAsync(Request("sleep", first.ApprovalFingerprint, ToolExecutionOrigin.AutonomousPlan), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.Null(controller.Terminated);
    }

    [Fact]
    public async Task DirectExplicitProcessTerminationDoesNotRepeatConfirmation()
    {
        var process = new ProcessIdentity(1234, 99, "sleep", CurrentUserOwner, 1, "S");
        var controller = new FakeProcessController([process]);

        var result = await new TerminateProcessToolAction(controller).ExecuteAsync(Request("sleep"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(process, controller.Terminated);
    }

    private static ToolExecutionRequest Request(string name, string? fingerprint = null, ToolExecutionOrigin origin = ToolExecutionOrigin.DirectUser) =>
        new(new FastIntent("terminate_process", new Dictionary<string, object?> { ["name"] = name }, 1), null, fingerprint is null ? null : new ToolApproval("terminate_process", fingerprint), origin);

    private const int CurrentUserOwner = 1000;

    private sealed class FakeProcessController(IReadOnlyList<ProcessIdentity> processes) : IProcessController
    {
        public IReadOnlyList<ProcessIdentity> Processes { get; set; } = processes;
        public ProcessIdentity? Terminated { get; private set; }
        public bool IsProcessControlAvailable { get; init; } = true;
        public bool IsOwnedByCurrentUser(ProcessIdentity process) => process.OwnerUid == CurrentUserOwner;
        public Task<IReadOnlyList<ProcessIdentity>> ListProcessesAsync(CancellationToken cancellationToken) => Task.FromResult(Processes);
        public Task<bool> TerminateAsync(ProcessIdentity process, CancellationToken cancellationToken)
        {
            Terminated = process;
            return Task.FromResult(true);
        }
    }
}
