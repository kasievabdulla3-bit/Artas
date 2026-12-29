using System.Text.Json;
using Artas.Core.Customization;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Customization;
using Artas.Execution.Orchestration;
using Xunit;

namespace Artas.Core.Tests.Customization;

public sealed class CustomCommandServiceTests
{
    [Fact]
    public void NormalizeKeyUsesExpectedCyrillicTransliterationAndPunctuationRemoval()
    {
        Assert.Equal("privetproveryaysvyaz", CustomCommandService.NormalizeKey(" Привет, проверяй связь! "));
        Assert.Equal("zhschtsyu", CustomCommandService.NormalizeKey("ж щ ц ю"));
    }

    [Fact]
    public void ValidationAcceptsBoundedSafeWorkflowAndRejectsDuplicateNormalizedTriggers()
    {
        const string valid = """
            [
              {
                "triggers": ["проверь статус"],
                "actions": [
                  { "tool": "get_system_info", "args": {} },
                  { "tool": "get_volume", "args": {} }
                ],
                "reply": "готово"
              }
            ]
            """;
        Assert.True(CustomCommandService.TryValidateText(valid, out var commands, out var error));
        Assert.Null(error);
        Assert.Single(commands);
        Assert.Equal(2, commands[0].Actions.Count);

        const string duplicate = """
            [
              { "triggers": ["проверь статус"], "actions": [], "reply": "a" },
              { "triggers": ["проверь, статус!"], "actions": [], "reply": "b" }
            ]
            """;
        Assert.False(CustomCommandService.TryValidateText(duplicate, out _, out error));
        Assert.Contains("дублирует", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not json", "JSON")]
    [InlineData("{}", "массив")]
    [InlineData("""[{"triggers":["okay"],"actions":[{"tool":"delete_path","args":{"path":"x"}}]}]""", "не разрешено")]
    [InlineData("""[{"triggers":["okay"],"actions":[{"tool":"open_url","args":{"url":"https://example.com","extra":1}}]}]""", "неверные аргументы")]
    [InlineData("""[{"triggers":["okay"],"actions":[{"tool":"set_volume","args":{"level":101}}]}]""", "неверные аргументы")]
    [InlineData("""[{"triggers":["okay"],"actions":[{"tool":"open_url","args":{"url":{"nested":true}}}]}]""", "scalar")]
    [InlineData("""[{"triggers":["okay"],"actions":[],"reply":"password=supersecret123"}]""", "секрет")]
    [InlineData("""[{"triggers":["okay"],"actions":[],"reply":"x","unknown":true}]""", "неподдерживаемые")]
    public void ValidationRejectsMalformedUnsafeOrSchemaInvalidDocuments(string raw, string expected)
    {
        Assert.False(CustomCommandService.TryValidateText(raw, out _, out var error));
        Assert.Contains(expected, error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExactAndBoundedSubstringTriggersHotReloadFromStore()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "custom_commands.json");
            WriteStore(path, "проверь статус", "get_datetime", "first");
            var dispatcher = new ToolDispatcher([new ProbeToolAction("get_datetime"), new ProbeToolAction("get_volume")]);
            var service = new CustomCommandService(path, dispatcher);

            Assert.NotNull(service.Match("проверь статус"));
            Assert.NotNull(service.Match("пожалуйста проверь статус сейчас"));
            Assert.Null(service.Match("совсем другая команда"));

            WriteStore(path, "громкость статус", "get_volume", "second");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            Assert.Null(service.Match("проверь статус"));
            var match = service.Match("громкость статус");
            Assert.NotNull(match);
            Assert.Equal("second", match!.Reply);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ExecutionRunsInOrderAndStopsAfterFirstFailure()
    {
        var directory = CreateTempDirectory();
        try
        {
            var first = new ProbeToolAction("get_datetime");
            var failing = new ProbeToolAction("get_volume", ToolExecutionResult.Failed("volume backend unavailable"));
            var never = new ProbeToolAction("network_status");
            WriteStore(Path.Combine(directory, "custom_commands.json"), null, null, null, """
                [
                  {
                    "triggers": ["workflow"],
                    "actions": [
                      { "tool": "get_datetime", "args": {} },
                      { "tool": "get_volume", "args": {} },
                      { "tool": "network_status", "args": {} }
                    ],
                    "reply": "custom reply"
                  }
                ]
                """);
            var service = new CustomCommandService(Path.Combine(directory, "custom_commands.json"), new ToolDispatcher([first, failing, never]));
            var command = service.Match("workflow");
            Assert.NotNull(command);

            var result = await service.ExecuteAsync(command!, "workflow", null, CancellationToken.None);

            Assert.Equal(CustomCommandExecutionStatus.PartiallyCompleted, result.Status);
            Assert.Equal(1, result.CompletedActions);
            Assert.Equal(3, result.TotalActions);
            Assert.Equal(1, first.ExecuteCount);
            Assert.Equal(1, failing.ExecuteCount);
            Assert.Equal(0, never.ExecuteCount);
            Assert.Contains("volume backend unavailable", result.Message, StringComparison.Ordinal);
            Assert.Contains("не запускались действий: 1", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CancellationBeforeExecutionIsReportedWithoutStartingActions()
    {
        var directory = CreateTempDirectory();
        try
        {
            var action = new ProbeToolAction("get_datetime");
            var path = Path.Combine(directory, "custom_commands.json");
            WriteStore(path, "time workflow", "get_datetime", "done");
            var service = new CustomCommandService(path, new ToolDispatcher([action]));
            var command = service.Match("time workflow");
            Assert.NotNull(command);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            var result = await service.ExecuteAsync(command!, "time workflow", null, cancellation.Token);

            Assert.Equal(CustomCommandExecutionStatus.Cancelled, result.Status);
            Assert.Equal(0, result.CompletedActions);
            Assert.Equal(0, action.ExecuteCount);
            Assert.Contains("не запускалось", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SaveUsesValidatedCanonicalJsonAndOwnerOnlyFileOnUnix()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "custom_commands.json");
            var service = new CustomCommandService(path, new ToolDispatcher([new ProbeToolAction("get_datetime")]));
            var result = await service.SaveRawTextAsync("""[{"triggers":["время"],"actions":[{"tool":"get_datetime","args":{}}],"reply":"готово"}]""", CancellationToken.None);

            Assert.True(result.Success, result.Message);
            Assert.True(File.Exists(path));
            Assert.NotNull(service.Match("время"));
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidSaveDoesNotOverwriteExistingStore()
    {
        var directory = CreateTempDirectory();
        try
        {
            var path = Path.Combine(directory, "custom_commands.json");
            const string original = """[{"triggers":["valid trigger"],"actions":[],"reply":"ok"}]""";
            await File.WriteAllTextAsync(path, original);
            var service = new CustomCommandService(path, new ToolDispatcher([]));

            var result = await service.SaveRawTextAsync("""[{"triggers":["valid trigger"],"actions":[],"reply":"ok","bad":true}]""", CancellationToken.None);

            Assert.False(result.Success);
            Assert.Equal(original, await File.ReadAllTextAsync(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ValidationRejectsDuplicateJsonKeys()
    {
        const string duplicateCommandKey = """[{"triggers":["valid trigger"],"triggers":["other"],"actions":[]}]""";
        const string duplicateArgumentKey = """[{"triggers":["valid trigger"],"actions":[{"tool":"open_url","args":{"url":"https://example.com","url":"https://example.org"}}]}]""";

        Assert.False(CustomCommandService.TryValidateText(duplicateCommandKey, out _, out var commandError));
        Assert.Contains("duplicate keys", commandError, StringComparison.OrdinalIgnoreCase);
        Assert.False(CustomCommandService.TryValidateText(duplicateArgumentKey, out _, out var argumentError));
        Assert.Contains("duplicate keys", argumentError, StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-custom-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteStore(string path, string? trigger, string? tool, string? reply, string? exactJson = null)
    {
        var json = exactJson ?? $$"""
            [
              {
                "triggers": ["{{trigger}}"],
                "actions": [{ "tool": "{{tool}}", "args": {} }],
                "reply": "{{reply}}"
              }
            ]
            """;
        File.WriteAllText(path, json);
    }

    private sealed class ProbeToolAction(string tool, ToolExecutionResult? executionResult = null, bool requiresConfirmation = false, ToolRiskLevel risk = ToolRiskLevel.ReadOnly) : IToolAction
    {
        public ToolDefinition Definition { get; } = new(tool, tool, risk, false, false, false);

        public int ExecuteCount { get; private set; }

        public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(requiresConfirmation && request.Approval is null
                ? ToolValidationResult.RequiresConfirmation("needs approval", "target", "fingerprint")
                : ToolValidationResult.Allowed());

        public Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
        {
            ExecuteCount++;
            return Task.FromResult(executionResult ?? ToolExecutionResult.Success(tool + " done"));
        }
    }
}
