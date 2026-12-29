using System.Text.Json;
using Artas.Core.Routing;
using Xunit;

namespace Artas.Core.Tests.Routing;

public sealed class DeterministicRouterParityTests
{
    [Fact]
    public void BehaviorCorpusMatches()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine("Routing", "router_parity_corpus.json")));
        foreach (var testCase in document.RootElement.EnumerateArray())
        {
            var text = testCase.GetProperty("text").GetString()!;
            var intents = DeterministicRouter.Match(text);

            Assert.True(intents is { Count: 1 }, $"No single intent for: {text}");
            var intent = intents![0];
            Assert.Equal(testCase.GetProperty("tool").GetString(), intent.Tool);
            var expectedArguments = testCase.GetProperty("args");
            Assert.Equal(expectedArguments.EnumerateObject().Count(), intent.Arguments.Count);
            foreach (var expected in expectedArguments.EnumerateObject())
            {
                Assert.True(intent.Arguments.TryGetValue(expected.Name, out var actual), $"Missing {expected.Name} for: {text}");
                AssertArgumentEqual(expected.Value, actual, text);
            }
        }
    }

    [Fact]
    public void ParsesTwoIntentSequences()
    {
        var intents = DeterministicRouter.Match("создай папку alpha затем открой папку alpha");

        Assert.NotNull(intents);
        Assert.Equal(["create_folder", "open_folder"], intents.Select(intent => intent.Tool).ToArray());
    }

    [Fact]
    public void ParsesLaunchAndWindowCloseSequence()
    {
        var intents = DeterministicRouter.Match("запусти steam затем закрой окно браузер");

        Assert.NotNull(intents);
        Assert.Equal(["launch_app", "close_window"], intents.Select(intent => intent.Tool).ToArray());
    }

    [Fact]
    public void ParsesScreenshotAndMinimizeSequence()
    {
        var intents = DeterministicRouter.Match("сделай скриншот и сверни активное окно");

        Assert.NotNull(intents);
        Assert.Equal(["take_screenshot", "minimize_active_window"], intents.Select(intent => intent.Tool).ToArray());
    }

    [Fact]
    public void DoesNotInterceptOrdinaryQuestion()
    {
        Assert.Null(DeterministicRouter.Match("что такое квантовая запутанность?"));
    }

    [Fact]
    public void AnalyticalReportRequestUsesReportWorkflow()
    {
        var intents = DeterministicRouter.Match("подготовь доклад об искусственном интеллекте");

        Assert.NotNull(intents);
        Assert.Equal("compile_research_report", intents[0].Tool);
        Assert.Equal("искусственном интеллекте", intents[0].Arguments["topic"]);
    }

    [Fact]
    public void AdditionalRegressionCorpusMatches()
    {
        Assert.Equal("delete_path", SingleTool("удали дубликаты файлов в папке quarantine-root"));
        Assert.Equal("convert_folder_documents", SingleTool("конвертируй все txt файлы в папке batch в docx"));
        var pdfBatch = DeterministicRouter.Match("конвертируй все pdf файлы в папке batch в txt");
        Assert.True(pdfBatch is { Count: 1 });
        Assert.Equal("convert_folder_documents", pdfBatch![0].Tool);
        Assert.Equal("pdf", pdfBatch[0].Arguments["source_format"]);
        Assert.Equal("replace_in_file", SingleTool("замени в файле replace-me.txt «beta» на «omega» везде"));
        Assert.Equal("analyze_table", SingleTool("проанализируй таблицу table.csv"));
        Assert.Equal("analyze_table", SingleTool("покажи статистику по таблице table.csv"));
        Assert.Equal("analyze_table", SingleTool("проанализируй лист Продажи в таблице workbook.xlsx"));
        Assert.Equal("analyze_table", SingleTool("проанализируй таблицу workbook.xlsx лист Продажи"));
    }

    private static string SingleTool(string text)
    {
        var intents = DeterministicRouter.Match(text);
        Assert.True(intents is { Count: 1 }, $"No single intent for: {text}");
        return intents![0].Tool;
    }

    private static void AssertArgumentEqual(JsonElement expected, object? actual, string text)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.String:
                Assert.Equal(expected.GetString(), Assert.IsType<string>(actual));
                break;
            case JsonValueKind.Number:
                Assert.Equal(expected.GetInt32(), Convert.ToInt32(actual, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                Assert.Equal(expected.GetBoolean(), Assert.IsType<bool>(actual));
                break;
            default:
                Assert.Fail($"Unsupported expected argument kind {expected.ValueKind} for: {text}");
                break;
        }
    }
}
