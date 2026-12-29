using System.Text.Json;
using Artas.AI.Contracts;
using Artas.Core.Models;
using Artas.Core.Paths;
using Artas.Core.Privacy;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class AnalyzeProjectToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-project-analysis-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;
    private readonly ToolDispatcher _dispatcher;
    private readonly FakeLocalReasoningProvider _provider;

    public AnalyzeProjectToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
        _provider = new FakeLocalReasoningProvider(ValidStructuredSynthesis());
        _dispatcher = new ToolDispatcher([new AnalyzeProjectToolAction(_provider, contextSize: 4096)]);
    }

    [Fact]
    public async Task ProjectAnalysisProducesValidatedAttributedDocxWithoutCloudInput()
    {
        var project = Path.Combine(_rootPath, "demo");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(Path.Combine(project, "tests"));
        Directory.CreateDirectory(Path.Combine(project, "node_modules"));
        await File.WriteAllTextAsync(Path.Combine(project, "src", "main.py"), "import os\nfrom json import loads\n\nclass Worker:\n    pass\n\ndef run():\n    pass\n");
        await File.WriteAllTextAsync(Path.Combine(project, "tests", "test_app.py"), "def test_run():\n    pass\n");
        await File.WriteAllTextAsync(Path.Combine(project, "requirements.txt"), "requests>=2\nfastapi\n");
        await File.WriteAllTextAsync(Path.Combine(project, "package.json"), """{"dependencies":{"react":"latest"},"devDependencies":{"vite":"latest"}}""");
        await File.WriteAllTextAsync(Path.Combine(project, "demo.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Spectre.Console" Version="1.0" /></ItemGroup></Project>""");
        await File.WriteAllTextAsync(Path.Combine(project, "README.md"), "# Demo\nTODO: document\n");
        await File.WriteAllTextAsync(Path.Combine(project, "secrets.txt"), "token=" + new string('x', 24));
        await File.WriteAllTextAsync(Path.Combine(project, "node_modules", "ignored.js"), "TODO ignored");
        if (OperatingSystem.IsLinux())
        {
            File.CreateSymbolicLink(Path.Combine(project, "linked-src"), Path.Combine(project, "src"));
        }

        var result = await ExecuteAsync("demo", "analysis.docx");

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var target = Path.Combine(_rootPath, "analysis.docx");
        Assert.True(File.Exists(target));
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(target));
        }

        using (var document = WordprocessingDocument.Open(target, false))
        {
            Assert.Empty(new OpenXmlValidator().Validate(document));
        }

        var extracted = OfficeDocumentEditor.ReadText(target, ".docx", 30000, CancellationToken.None);
        Assert.Contains("Детерминированный профиль", extracted);
        Assert.Contains("demo", extracted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("requests", extracted);
        Assert.Contains("react", extracted);
        Assert.Contains("Spectre.Console", extracted);
        Assert.Contains("Worker", extracted);
        Assert.Contains("run", extracted);
        Assert.Contains("не аудит безопасности", extracted);
        Assert.Contains("не отправлялось внешним провайдерам", extracted);
        Assert.Contains("АРХИТЕКТУРНАЯ ОЦЕНКА", extracted);
        Assert.Contains("AI-черновик интерпретации", extracted);
        Assert.Contains("fake-local (local only)", extracted);
        Assert.Single(_provider.Requests);
        Assert.True(_provider.Requests[0].PrivacySensitive);
        Assert.Equal(ReasoningMode.StrongLocal, _provider.Requests[0].PreferredMode);
        Assert.Contains("архитектура", _provider.Requests[0].ResponseJsonSchema);
        Assert.DoesNotContain(new string('x', 24), _provider.Requests[0].Prompt);
        Assert.Contains("секретоподобных строк: 1", extracted);
        Assert.Contains("secrets.txt", extracted);
        Assert.Contains("generated/vendor", extracted);
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains("symlink/reparse aliases: 1", extracted);
        }

        Assert.DoesNotContain(new string('x', 24), extracted);
    }


    [Fact]
    public async Task InvalidInterpretationShapeGetsOneCorrectionRetry()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "demo"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "demo", "main.py"), "def run():\n    pass\n");
        var provider = new FakeLocalReasoningProvider("слишком коротко", ValidStructuredSynthesis());
        var action = new AnalyzeProjectToolAction(provider, contextSize: 4096);

        var result = await ExecuteAsync("demo", "retry.docx", action);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(2, provider.Requests.Count);
        Assert.Contains("deterministic validation", provider.Requests[1].Prompt);
        Assert.True(File.Exists(Path.Combine(_rootPath, "retry.docx")));
    }

    [Fact]
    public async Task ExternalProviderReportIsRejectedButDeterministicReportSurvives()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "demo"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "demo", "main.py"), "def run():\n    pass\n");
        var provider = new FakeLocalReasoningProvider(ValidSynthesis()) { UsedExternalProvider = true };
        var action = new AnalyzeProjectToolAction(provider, contextSize: 4096);

        var result = await ExecuteAsync("demo", "external.docx", action);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var extracted = OfficeDocumentEditor.ReadText(Path.Combine(_rootPath, "external.docx"), ".docx", 20000, CancellationToken.None);
        Assert.Contains("privacy boundary violated", extracted);
        Assert.DoesNotContain("АРХИТЕКТУРНАЯ ОЦЕНКА", extracted);
        Assert.Contains("Детерминированный профиль", extracted);
    }

    [Fact]
    public async Task EnglishInterpretationIsRejectedButDeterministicReportSurvives()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "demo"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "demo", "main.py"), "def run():\n    pass\n");
        var english = JsonSerializer.Serialize(new
        {
            архитектура = "This English interpretation is detailed enough to pass length and structural checks but violates the Russian report language contract.",
            сильные_стороны = "This English section describes strengths with enough detail to otherwise pass the deterministic synthesis validation.",
            риски = "This English section describes risks with enough detail to otherwise pass the deterministic synthesis validation.",
            следующие_шаги = "This English section describes next steps with enough detail to otherwise pass the deterministic synthesis validation.",
        });
        var provider = new FakeLocalReasoningProvider(english, english);
        var action = new AnalyzeProjectToolAction(provider, contextSize: 4096);

        var result = await ExecuteAsync("demo", "english.docx", action);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var extracted = OfficeDocumentEditor.ReadText(Path.Combine(_rootPath, "english.docx"), ".docx", 20000, CancellationToken.None);
        Assert.Contains("не написана преимущественно на русском языке", extracted);
        Assert.DoesNotContain("АРХИТЕКТУРНАЯ ОЦЕНКА", extracted);
        Assert.Contains("Детерминированный профиль", extracted);
    }

    [Fact]
    public async Task TinyContextSkipsInterpretationButKeepsDeterministicReport()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "demo"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "demo", "main.py"), "def run():\n    pass\n");
        var provider = new FakeLocalReasoningProvider(ValidSynthesis());
        var action = new AnalyzeProjectToolAction(provider, contextSize: 512);

        var result = await ExecuteAsync("demo", "tiny.docx", action);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Empty(provider.Requests);
        var extracted = OfficeDocumentEditor.ReadText(Path.Combine(_rootPath, "tiny.docx"), ".docx", 20000, CancellationToken.None);
        Assert.Contains("context window is too small", extracted);
        Assert.DoesNotContain("АРХИТЕКТУРНАЯ ОЦЕНКА", extracted);
    }

    [Fact]
    public void SynthesisValidationCanonicalizesDecoratedHeadingsAndRejectsUrls()
    {
        var decorated = ValidSynthesis()
            .Replace("АРХИТЕКТУРНАЯ ОЦЕНКА", "**АРХИТЕКТУРНАЯ ОЦЕНКА**", StringComparison.Ordinal)
            .Replace("СИЛЬНЫЕ СТОРОНЫ", "1. СИЛЬНЫЕ СТОРОНЫ:", StringComparison.Ordinal);

        var (synthesis, error) = AnalyzeProjectToolAction.CleanProjectSynthesis(decorated);
        Assert.Null(error);
        Assert.NotNull(synthesis);
        Assert.Null(AnalyzeProjectToolAction.CleanProjectSynthesis(ValidSynthesis() + "\nhttps://example.com").Synthesis);
        Assert.Null(AnalyzeProjectToolAction.CleanProjectSynthesis(ValidSynthesis() + "\nПроект использует Python 2.").Synthesis);
        Assert.Null(AnalyzeProjectToolAction.CleanProjectSynthesis(ValidSynthesis() + "\nОтсутствие уязвимостей доказано сканированием.").Synthesis);
    }

    [Fact]
    public async Task ExistingOutputAndNonDirectoryAreBlockedWithoutOverwrite()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "demo"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "analysis.docx"), "keep");
        var existing = await ExecuteAsync("demo", "analysis.docx");
        Assert.Equal(ToolExecutionStatus.Blocked, existing.Status);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(_rootPath, "analysis.docx")));

        await File.WriteAllTextAsync(Path.Combine(_rootPath, "file.txt"), "x");
        var file = await ExecuteAsync("file.txt", "other.docx");
        Assert.Equal(ToolExecutionStatus.Blocked, file.Status);
    }

    [Fact]
    public async Task SymlinkProjectRootIsBlocked()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(_rootPath, "real-project"));
        File.CreateSymbolicLink(Path.Combine(_rootPath, "linked-project"), Path.Combine(_rootPath, "real-project"));

        var result = await ExecuteAsync("linked-project", "analysis.docx");

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "analysis.docx")));
    }

    [Fact]
    public async Task ApiOnlyModeDoesNotSilentlyUseLocalOnlyProjectAnalysis()
    {
        var runtime = new RuntimeReasoningSettings(new System.Text.Json.Nodes.JsonObject());
        runtime.SetApiOnly(true);
        var action = new AnalyzeProjectToolAction(_provider, contextSize: 4096, runtimeReasoningSettings: runtime);

        var result = await ExecuteAsync("demo", "analysis.docx", action);

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("только API", result.Message);
        Assert.Empty(_provider.Requests);
        Assert.False(File.Exists(Path.Combine(_rootPath, "analysis.docx")));
    }

    [Fact]
    public void DependencyExtractionCoversModernDotnetAndMalformedInputFailsClosed()
    {
        Assert.Equal(["Spectre.Console"], ProjectEvidenceScanner.ExtractDependencies("demo.csproj", ".csproj", """<Project><ItemGroup><PackageReference Include="Spectre.Console" Version="1" /></ItemGroup></Project>"""));
        Assert.Empty(ProjectEvidenceScanner.ExtractDependencies("package.json", ".json", "not json"));
        Assert.Equal(["CommunityToolkit.Mvvm"], ProjectEvidenceScanner.ExtractDependencies("Directory.Packages.props", ".props", """<Project><ItemGroup><PackageVersion Include="CommunityToolkit.Mvvm" Version="8" /></ItemGroup></Project>"""));
    }

    [Fact]
    public void DistinctSecretScanCountsOverlappingShapesOnce()
    {
        var text = "sk-proj-" + new string('a', 30);
        var distinct = PrivacyGateway.ScanDistinct(text);
        var total = distinct.Sum(finding => finding.Count);

        Assert.Equal(1, total);
        Assert.Equal(1, PrivacyGateway.ScanDistinct("token=" + new string('x', 24)).Sum(finding => finding.Count));
    }

    private async Task<ToolExecutionResult> ExecuteAsync(string folder, string target, AnalyzeProjectToolAction? action = null)
    {
        var intent = new FastIntent("analyze_project", new Dictionary<string, object?> { ["folder"] = folder, ["path"] = target }, .95);
        var dispatcher = action is null ? _dispatcher : new ToolDispatcher([action]);
        return await dispatcher.ExecuteAsync(new ToolExecutionRequest(intent, _root, null), CancellationToken.None);
    }



    private static string ValidStructuredSynthesis() => JsonSerializer.Serialize(new
    {
        архитектура = "Проект выглядит как небольшое модульное приложение с явными точками входа, манифестами и разделением исходников и тестов. Evidence ограничено статическим scan, поэтому нельзя уверенно оценивать runtime поведение или реальную архитектуру интеграций.",
        сильные_стороны = "В репозитории есть манифесты зависимостей, документация, тестоподобные файлы и понятная верхнеуровневая структура. Это упрощает локальную проверку, onboarding и дальнейшее развитие проекта.",
        риски = "Bounded scan не доказывает качество кода и не является аудитом безопасности. Секретоподобные строки требуют ручной проверки, а пропущенные generated/vendor области могут скрывать дополнительный контекст.",
        следующие_шаги = "Сначала проверить секретоподобные находки локально и удалить или ротировать подтверждённые секреты. Затем запустить реальные тесты, дополнить документацию и повторить анализ после очистки generated artifacts.",
    });

    private static string ValidSynthesis() =>
        "АРХИТЕКТУРНАЯ ОЦЕНКА\n"
        + "Проект выглядит как небольшое модульное приложение с явными точками входа, манифестами и разделением исходников и тестов. Evidence ограничено статическим scan, поэтому нельзя уверенно оценивать runtime поведение или реальную архитектуру интеграций.\n"
        + "СИЛЬНЫЕ СТОРОНЫ\n"
        + "В репозитории есть манифесты зависимостей, документация, тестоподобные файлы и понятная верхнеуровневая структура. Это упрощает локальную проверку, onboarding и дальнейшее развитие проекта.\n"
        + "РИСКИ И ТЕХНИЧЕСКИЙ ДОЛГ\n"
        + "Bounded scan не доказывает качество кода и не является аудитом безопасности. Секретоподобные строки требуют ручной проверки, а пропущенные generated/vendor области могут скрывать дополнительный контекст.\n"
        + "РЕКОМЕНДУЕМЫЕ СЛЕДУЮЩИЕ ШАГИ\n"
        + "Сначала проверить секретоподобные находки локально и удалить или ротировать подтверждённые секреты. Затем запустить реальные тесты, дополнить документацию и повторить анализ после очистки generated artifacts.";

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
        try
        {
            Directory.Delete(_rootPath, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
