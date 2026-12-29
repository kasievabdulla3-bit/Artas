using System.Text.Json.Nodes;
using Artas.AI;
using Xunit;

namespace Artas.Core.Tests;

public sealed class AssistantContentTests
{
    [Theory]
    [InlineData("<think>private</think> final", "final")]
    [InlineData("  <think>unfinished", null)]
    [InlineData(" <think>a</think><think>b</think> ", null)]
    [InlineData("Use <think> for markup", "Use <think> for markup")]
    [InlineData(null, null)]
    public void ReadsFinalTextOnly(string? input, string? expected)
        => Assert.Equal(expected, AssistantContent.Read(new JsonObject { ["content"]=input, ["reasoning_content"]="private" }));

    [Theory]
    [InlineData(1200, 583, false, 583)]
    [InlineData(1200, 583, true, 1200)]
    [InlineData(1200, 45, false, 1200)]
    [InlineData(320, 4096, false, 320)]
    public void FitsOnlyPlainTextRepliesWhenThePromptFits(int requested, int available, bool structured, int expected)
        => Assert.Equal(expected, Artas.Execution.Reasoning.LocalLlamaReasoningProvider.FitResponseBudget(requested,available,structured));

    [Fact]
    public void CombinesVisiblePartsOnly()
        => Assert.Equal("one two", AssistantContent.Read(JsonNode.Parse("""
            {"content":[{"type":"text","text":"one "},{"type":"reasoning","text":"private"},{"type":"output_text","text":"two"}]}
            """)));
}
