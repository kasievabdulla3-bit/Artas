using Artas.Core.Errors;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ToolDispatcherTests
{
    [Fact]
    public async Task UnknownToolIsBlocked()
    {
        var dispatcher = new ToolDispatcher([]);

        var result = await dispatcher.ExecuteAsync(Request("missing_tool"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
    }

    [Fact]
    public async Task ConfirmationIsRequiredBeforeDestructiveExecution()
    {
        var action = new FakeAction(ToolValidationResult.RequiresConfirmation("exact target requires confirmation", "file.txt", "fingerprint"), executed: false);
        var dispatcher = new ToolDispatcher([action]);

        var result = await dispatcher.ExecuteAsync(Request("fake"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.False(action.ExecuteCalled);
    }

    [Fact]
    public async Task ApprovedConfirmationExecutes()
    {
        var action = new FakeAction(ToolValidationResult.RequiresConfirmation("exact target requires confirmation", "file.txt", "fingerprint"), executed: true);
        var dispatcher = new ToolDispatcher([action]);

        var result = await dispatcher.ExecuteAsync(Request("fake", approved: true), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.True(action.ExecuteCalled);
    }

    [Fact]
    public async Task ValidationArtasExceptionBecomesBlockedResult()
    {
        var action = new ThrowingValidationAction();
        var dispatcher = new ToolDispatcher([action]);

        var result = await dispatcher.ExecuteAsync(Request("throwing"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Equal("unsafe", result.Message);
    }

    [Fact]
    public async Task ApprovalForDifferentExactTargetDoesNotExecute()
    {
        var action = new FakeAction(ToolValidationResult.RequiresConfirmation("exact target requires confirmation", "file.txt", "fingerprint"), executed: true);
        var dispatcher = new ToolDispatcher([action]);
        var request = new ToolExecutionRequest(
            new FastIntent("fake", new Dictionary<string, object?>(), .9),
            null,
            new ToolApproval("fake", "other-fingerprint"));

        var result = await dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, result.Status);
        Assert.False(action.ExecuteCalled);
    }

    [Fact]
    public async Task BackendInvalidOperationBecomesFailureInsteadOfCrashingCommand()
    {
        var dispatcher = new ToolDispatcher([new InvalidOperationAction()]);

        var result = await dispatcher.ExecuteAsync(Request("invalid_operation"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("безопасной ошибкой", result.Message);
    }

    [Fact]
    public async Task CancellationReturnsCancelledResult()
    {
        var action = new CancellingAction();
        var dispatcher = new ToolDispatcher([action]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await dispatcher.ExecuteAsync(Request("cancel"), cancellation.Token);

        Assert.Equal(ToolExecutionStatus.Cancelled, result.Status);
    }

    private static ToolExecutionRequest Request(string tool, bool approved = false) =>
        new(new FastIntent(tool, new Dictionary<string, object?>(), .9), null, approved ? new ToolApproval(tool, "fingerprint") : null);

    private sealed class FakeAction(ToolValidationResult validation, bool executed) : IToolAction
    {
        public ToolDefinition Definition { get; } = new("fake", "fake", ToolRiskLevel.Destructive, false, true, false);

        public bool ExecuteCalled { get; private set; }

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) => Task.FromResult(validation);

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
        {
            ExecuteCalled = true;
            return Task.FromResult(executed ? ToolExecutionResult.Success("done") : ToolExecutionResult.Failed("unexpected"));
        }
    }

    private sealed class ThrowingValidationAction : IToolAction
    {
        public ToolDefinition Definition { get; } = new("throwing", "throwing", ToolRiskLevel.ReadOnly, false, false, false);

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
            throw new ArtasException(ArtasErrorCode.InvalidInput, "unsafe");

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ToolExecutionResult.Success("unreachable"));
    }

    private sealed class InvalidOperationAction : IToolAction
    {
        public ToolDefinition Definition { get; } = new("invalid_operation", "invalid operation", ToolRiskLevel.ReadOnly, false, false, false);

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) => Task.FromResult(ToolValidationResult.Allowed());

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("backend unavailable");
    }

    private sealed class CancellingAction : IToolAction
    {
        public ToolDefinition Definition { get; } = new("cancel", "cancel", ToolRiskLevel.ReadOnly, false, false, false);

        public async Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            return ToolValidationResult.Allowed();
        }

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ToolExecutionResult.Success("unreachable"));
    }
}
