using Artas.AI.Contracts;
using Artas.Core.Models;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class DocumentSummaryTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-summary-tests-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;

    public DocumentSummaryTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
    }

    [Fact]
    public async Task SummaryUsesLocalProviderRedactsSecretsAndWritesVerifiedDocx()
    {
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "report.txt"), "Проект Artas помогает пользователю автоматизировать локальные задачи. Документ описывает цели, ограничения, архитектуру и практические результаты. Важно сохранять приватность и проверять действия. Ключ: " + secret + " Дополнительный текст делает источник достаточно содержательным для честного резюме.");
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var result = await action.ExecuteAsync(Request("report.txt", string.Empty), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var target = Path.Combine(_rootPath, "резюме - report.docx");
        Assert.True(File.Exists(target));
        Assert.Single(provider.Requests);
        var request = provider.Requests[0];
        Assert.True(request.PrivacySensitive);
        Assert.Equal(ReasoningMode.StrongLocal, request.PreferredMode);
        Assert.Contains("<untrusted_document_content>", request.Prompt);
        Assert.DoesNotContain(secret, request.Prompt);
        Assert.Contains("[REDACTED_SECRET]", request.Prompt);
        var extracted = OfficeDocumentEditor.ReadText(target, ".docx", 20000, CancellationToken.None);
        Assert.Contains("КРАТКОЕ РЕЗЮМЕ", extracted);
        Assert.Contains("не заменяет чтение оригинала", extracted);
        Assert.Contains("local only", extracted);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(target));
        }
    }


    [Fact]
    public async Task ApiOnlyModeDoesNotSilentlyUseLocalOnlySummaryWorkflow()
    {
        var runtime = new RuntimeReasoningSettings(new System.Text.Json.Nodes.JsonObject());
        runtime.SetApiOnly(true);
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096, runtimeReasoningSettings: runtime);

        var validation = await action.ValidateAsync(Request("report.txt", string.Empty), CancellationToken.None);
        var result = await action.ExecuteAsync(Request("report.txt", string.Empty), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("только API", validation.Explanation);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task DeterministicSummaryCommandRunsEndToEndInsideTrustedRoot()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "report.txt"), "Это достаточно длинный документ о локальной автоматизации, безопасной обработке файлов, проверке результатов, ограничениях модели и практических шагах пользователя.");
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var orchestrator = new DeterministicCommandOrchestrator(new ToolDispatcher([new SummarizeDocumentToolAction(provider, contextSize: 4096)]));

        var result = await orchestrator.ExecuteAsync("резюмируй документ report.txt", _root, null, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.Completed, result.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "резюме - report.docx")));
    }

    [Fact]
    public async Task InvalidModelShapeGetsOneCorrectionRetry()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "notes.txt"), "Это достаточно длинный документ о планировании релиза, рисках, архитектуре, проверке качества и практических шагах команды. Он содержит несколько важных решений и ограничений для итогового резюме.");
        var provider = new FakeLocalReasoningProvider("слишком коротко", ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var result = await action.ExecuteAsync(Request("notes.txt", "custom-summary.docx"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains("deterministic validation", provider.Requests[1].Prompt);
        Assert.True(File.Exists(Path.Combine(_rootPath, "custom-summary.docx")));
    }

    [Fact]
    public async Task ExternalProviderReportIsRejectedBeforeWriting()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "private.txt"), "Это достаточно длинный приватный документ с описанием внутренних решений, пользовательских данных, ограничений безопасности и дальнейших действий команды проекта.");
        var provider = new FakeLocalReasoningProvider(ValidSummary()) { UsedExternalProvider = true };
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var result = await action.ExecuteAsync(Request("private.txt", string.Empty), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "резюме - private.docx")));
    }

    [Fact]
    public async Task MalformedPdfIsHonestlyBlockedBeforeModelUse()
    {
        await File.WriteAllBytesAsync(Path.Combine(_rootPath, "scan.pdf"), "%PDF-1.7\n"u8.ToArray());
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var result = await action.ExecuteAsync(Request("scan.pdf", string.Empty), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task DigitalPdfTextReachesLocalSummaryProviderWithoutCloudFallback()
    {
        const string pdfText = "Local PDF extraction verifies document summarization with transparent bounded processing.";
        SimplePdfTestFile.Write(Path.Combine(_rootPath, "digital.pdf"), pdfText);
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var result = await action.ExecuteAsync(Request("digital.pdf", string.Empty), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Single(provider.Requests);
        Assert.Contains(pdfText, provider.Requests[0].Prompt);
        Assert.Equal(ReasoningMode.StrongLocal, provider.Requests[0].PreferredMode);
        Assert.True(File.Exists(Path.Combine(_rootPath, "резюме - digital.docx")));
    }

    [Fact]
    public async Task ExistingSummaryTargetIsNotOverwritten()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "report.txt"), "Это достаточно длинный документ с несколькими важными наблюдениями, решениями, ограничениями и выводами для проверки механизма резюмирования.");
        var target = Path.Combine(_rootPath, "summary.docx");
        await File.WriteAllTextAsync(target, "user-owned");
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var validation = await action.ValidateAsync(Request("report.txt", "summary.docx"), CancellationToken.None);
        var result = await action.ExecuteAsync(Request("report.txt", "summary.docx"), CancellationToken.None);

        Assert.Equal(ToolValidationStatus.Blocked, validation.Status);
        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Equal("user-owned", await File.ReadAllTextAsync(target));
        Assert.Empty(provider.Requests);
    }




    [Fact]
    public async Task SecretOnlyContentIsNotSentToModel()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "notes.txt"), "sk-1234567890abcdefghijklmnopqrstuvwxyzabcdef");
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 4096);

        var result = await action.ExecuteAsync(Request("notes.txt", string.Empty), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task TinyConfiguredContextFailsClosedBeforeModelUse()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "report.txt"), "Это достаточно длинный документ с важными наблюдениями, решениями, ограничениями и практическими выводами для проверки честного локального резюмирования.");
        var provider = new FakeLocalReasoningProvider(ValidSummary());
        var action = new SummarizeDocumentToolAction(provider, contextSize: 512);

        var result = await action.ExecuteAsync(Request("report.txt", string.Empty), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("context window", result.Message + result.UserFacingDetail);
        Assert.Empty(provider.Requests);
        Assert.False(File.Exists(Path.Combine(_rootPath, "резюме - report.docx")));
    }

    [Fact]
    public void DecoratedExactHeadingsAreCanonicalizedWithoutAcceptingMissingSections()
    {
        var decorated = ValidSummary()
            .Replace("КРАТКОЕ РЕЗЮМЕ", "**КРАТКОЕ РЕЗЮМЕ**", StringComparison.Ordinal)
            .Replace("КЛЮЧЕВЫЕ ПУНКТЫ", "1. КЛЮЧЕВЫЕ ПУНКТЫ:", StringComparison.Ordinal);

        var (summary, error) = SummarizeDocumentToolAction.CleanDocumentSummary(decorated);

        Assert.Null(error);
        Assert.NotNull(summary);
        Assert.Contains("\nКРАТКОЕ РЕЗЮМЕ\n", "\n" + summary + "\n");
        Assert.Contains("\nКЛЮЧЕВЫЕ ПУНКТЫ\n", "\n" + summary + "\n");

        var (missingSummary, missingError) = SummarizeDocumentToolAction.CleanDocumentSummary(decorated.Replace("ОГРАНИЧЕНИЯ ИСТОЧНИКА", "ОГРАНИЧЕНИЯ", StringComparison.Ordinal));
        Assert.Null(missingSummary);
        Assert.Contains("ОГРАНИЧЕНИЯ ИСТОЧНИКА", missingError);
    }


    [Fact]
    public void PreambleAndEmptyRequiredSectionsAreRejected()
    {
        var withPreamble = "Вот результат:\n" + ValidSummary();
        Assert.Null(SummarizeDocumentToolAction.CleanDocumentSummary(withPreamble).Summary);

        var lines = ValidSummary().Split('\n').ToList();
        var headingIndex = lines.IndexOf("КЛЮЧЕВЫЕ ПУНКТЫ");
        lines.RemoveAt(headingIndex + 1);
        Assert.Null(SummarizeDocumentToolAction.CleanDocumentSummary(string.Join('\n', lines)).Summary);
    }

    private ToolExecutionRequest Request(string source, string path) =>
        new(new FastIntent("summarize_document", new Dictionary<string, object?> { ["source"] = source, ["path"] = path }, .95), _root, null);

    private static string ValidSummary() =>
        "КРАТКОЕ РЕЗЮМЕ\n"
        + "Документ описывает локального оператора, его цели, ограничения и практическую архитектуру. Основная мысль состоит в том, что автоматизация должна оставаться прозрачной и проверяемой для пользователя.\n"
        + "КЛЮЧЕВЫЕ ПУНКТЫ\n"
        + "Отмечены локальная обработка данных, явные подтверждения опасных действий, осторожная маршрутизация моделей и необходимость измерять реальное поведение вместо предположений.\n"
        + "ВАЖНЫЕ ДЕТАЛИ\n"
        + "Текст подчёркивает приватность, bounded extraction, контроль изменений и аккуратное отношение к пользовательским файлам. Эти детали влияют на безопасность итогового workflow.\n"
        + "ОГРАНИЧЕНИЯ ИСТОЧНИКА\n"
        + "Резюме основано только на показанном фрагменте и может не охватывать весь документ, поэтому оно не заменяет чтение оригинала.";

    private sealed class FakeLocalReasoningProvider(params string[] responses) : ILocalReasoningProvider
    {
        private int _index;
        public List<ReasoningRequest> Requests { get; } = [];
        public bool UsedExternalProvider { get; init; }
        public ReasoningMode Mode => ReasoningMode.FastLocal;

        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var text = responses[Math.Min(_index, responses.Length - 1)];
            _index++;
            return Task.FromResult(new ReasoningResponse(text, ReasoningMode.FastLocal, "fake-local", UsedExternalProvider));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
