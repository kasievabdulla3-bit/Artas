using System.Text.Json.Nodes;
using Artas.Core.Models;
using Xunit;

namespace Artas.Core.Tests.Configuration;

public sealed class RuntimeReasoningSettingsTests
{
    [Fact]
    public void FromSettingsUsesSafeDefaultsForMissingOrMalformedValues()
    {
        var settings = new JsonObject
        {
            ["enable_thinking"] = "yes",
            ["deepseek_enabled"] = 0,
            ["deepseek_model"] = 42,
        };

        var snapshot = RuntimeReasoningSettings.FromSettings(settings);

        Assert.False(snapshot.ThinkingEnabled);
        Assert.True(snapshot.DeepSeekEnabled);
        Assert.Equal(RuntimeReasoningSettings.DeepSeekChatModel, snapshot.DeepSeekModel);
    }

    [Fact]
    public void InvalidDeepSeekModelUpdateIsRejectedWithoutMutatingPreviousSnapshot()
    {
        var settings = new RuntimeReasoningSettings(new JsonObject());
        var before = settings.Snapshot;

        Assert.Throws<ArgumentOutOfRangeException>(() => settings.Update(new RuntimeReasoningSettingsSnapshot(true, false, "invalid-model")));

        Assert.Equal(before, settings.Snapshot);
    }
}
