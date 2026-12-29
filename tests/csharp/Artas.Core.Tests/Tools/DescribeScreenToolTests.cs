using Artas.AI.Contracts;
using Artas.Automation.Contracts;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class DescribeScreenToolTests
{
    [Fact]
    public async Task DescribeScreenReturnsBoundedLocalSemanticEvidence()
    {
        var provider = new FakeSemanticProvider(new ScreenSemanticSnapshot(true, "Editor", null, [new ScreenSemanticElement("Save", "push-button", true)], 1, false, true));
        var action = new DescribeScreenToolAction(provider);

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("локально", result.Message);
        Assert.Contains("window_title", result.UserFacingDetail);
        Assert.Contains("Save", result.UserFacingDetail);
        Assert.False(result.AllowsRecoveryPlanning);
    }

    [Fact]
    public async Task UnavailableSemanticInspectionIsHonestFailure()
    {
        var action = new DescribeScreenToolAction(new FakeSemanticProvider(new ScreenSemanticSnapshot(false, null, "no accessibility bus", [], 0, false, false)));

        var result = await action.ExecuteAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.Contains("недоступно", result.Message);
    }

    [Theory]
    [InlineData("переведи экран","translate")]
    [InlineData("переведи текст на экране на русский","translate")]
    [InlineData("проанализируй активное окно","analyze")]
    public async Task ScreenRequestsUseLocalDataWithoutCloudFallback(string phrase, string operation)
    {
        var intent = Assert.Single(DeterministicRouter.Match(phrase)!);
        Assert.Equal(operation,intent.Arguments["operation"]);
        var llm = new LocalModel();
        var provider = new FakeSemanticProvider(new ScreenSemanticSnapshot(true, "Editor",null,
            [new ScreenSemanticElement("Save","button",true)],1,false,true));
        var action = new DescribeScreenToolAction(provider,llm);
        var result = await action.ExecuteAsync(new ToolExecutionRequest(intent,null,null),CancellationToken.None);
        Assert.Equal("Сохранить", result.UserFacingDetail);
        Assert.Contains("Save",llm.Last!.Prompt);
        Assert.False(llm.Last.CloudFallbackAllowed);
        Assert.True(llm.Last.PrivacySensitive);
    }

    private sealed class LocalModel : ILocalReasoningProvider
    {
        public ReasoningMode Mode => ReasoningMode.StrongLocal;
        public ReasoningRequest? Last { get; private set; }
        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(new ReasoningResponse("Сохранить", Mode,"local",false));
        }
    }

    private static ToolExecutionRequest Request() =>
        new(new FastIntent("describe_screen", new Dictionary<string, object?>(), .98), null, null);

    private sealed class FakeSemanticProvider(ScreenSemanticSnapshot snapshot) : ISemanticScreenContextProvider
    {
        public Task<ScreenSemanticSnapshot> CaptureAsync(int maxElements, CancellationToken cancellationToken) => Task.FromResult(snapshot);
    }
}
