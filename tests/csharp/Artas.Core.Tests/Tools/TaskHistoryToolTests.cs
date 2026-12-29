using Artas.AI.Contracts;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;
using Artas.Infrastructure.Memory;
using Artas.Infrastructure.Tasks;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class TaskHistoryToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-task-history-" + Guid.NewGuid().ToString("N"));
    private readonly string _eventPath;
    private readonly TrustedRoot _root;

    public TaskHistoryToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
        _eventPath = Path.Combine(_rootPath, "task_events.jsonl");
    }

    [Fact]
    public async Task AutonomousRunIsRecordedAndReadableThroughDeterministicHistoryTool()
    {
        var store = new TaskEventStore(_eventPath);
        var provider = new FakeReasoningProvider("[{\"instruction\":\"создай папку alpha\",\"tool\":\"create_folder\",\"args\":{\"path\":\"alpha\"}}]");
        var orchestrator = CreateOrchestrator(store, provider);

        var result = await orchestrator.ExecuteAsync("подготовь проект alpha", _root, null, CancellationToken.None);

        Assert.Equal(AutonomousOrchestrationStatus.Completed, result.Status);
        Assert.NotNull(result.RunId);
        var action = new GetTaskHistoryToolAction(store);
        var history = await action.ExecuteAsync(new ToolExecutionRequest(new FastIntent("get_task_history", new Dictionary<string, object?> { ["limit"] = 5 }, .95), _root, null), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, history.Status);
        Assert.Contains("подготовь проект alpha", history.UserFacingDetail);
        Assert.Contains("выполнена", history.UserFacingDetail);
        Assert.Contains("шагов 1/1", history.UserFacingDetail);

        var snapshot = store.ReadRecent(5);
        var run = Assert.Single(snapshot.Runs);
        Assert.NotNull(run.StartedAt);
        Assert.NotNull(run.FinishedAt);
        var step = Assert.Single(run.Steps);
        Assert.Equal("создай папку alpha", step.Instruction);
        Assert.Equal("create_folder", step.Tool);
        Assert.Equal("success", step.Status);
        Assert.NotNull(step.DurationMs);
    }


    [Fact]
    public async Task CompletedAutonomousRunIsRememberedWithoutRawStepOutput()
    {
        var store = new TaskEventStore(_eventPath);
        var memory = new JsonLocalMemoryStore(Path.Combine(_rootPath, "memory.json"));
        memory.RememberFact("проект alpha", "используй папку alpha");
        var provider = new FakeReasoningProvider("[{\"instruction\":\"создай папку alpha\",\"tool\":\"create_folder\",\"args\":{\"path\":\"alpha\"}}]");
        var files = new SafeTextFileStore();
        var orchestrator = new AutonomousCommandOrchestrator(new ToolDispatcher([
            new CreateFolderToolAction(), new CreateFileToolAction(), new ReadTextFileToolAction(files),
        ]), provider, store, memory);

        var result = await orchestrator.ExecuteAsync("подготовь проект alpha", _root, null, CancellationToken.None);

        Assert.Equal(AutonomousOrchestrationStatus.Completed, result.Status);
        Assert.True(provider.LastContainsMemoryContext);
        Assert.Contains("<untrusted_memory>", provider.LastPrompt);
        Assert.Contains("используй папку alpha", provider.LastPrompt);
        var remembered = Assert.Single(memory.Load().Tasks);
        Assert.Equal("подготовь проект alpha", remembered.Objective);
        Assert.True(remembered.Success);
        Assert.Equal(["create_folder"], remembered.Tools);
    }

    [Fact]
    public async Task IncognitoMemoryDisablesPlannerRecallAndAutomaticTaskWrite()
    {
        var store = new TaskEventStore(_eventPath);
        var memory = new JsonLocalMemoryStore(Path.Combine(_rootPath, "memory.json"));
        memory.RememberFact("проект alpha", "используй папку alpha");
        var automaticMemory = new Artas.Core.Memory.AutomaticMemoryState();
        automaticMemory.SetIncognitoEnabled(true);
        var provider = new FakeReasoningProvider("[{\"instruction\":\"создай папку alpha\",\"tool\":\"create_folder\",\"args\":{\"path\":\"alpha\"}}]");
        var orchestrator = new AutonomousCommandOrchestrator(new ToolDispatcher([
            new CreateFolderToolAction(),
        ]), provider, store, memory, automaticMemoryState: automaticMemory);

        var result = await orchestrator.ExecuteAsync("подготовь проект alpha", _root, null, CancellationToken.None);

        Assert.Equal(AutonomousOrchestrationStatus.Completed, result.Status);
        Assert.False(provider.LastContainsMemoryContext);
        Assert.DoesNotContain("<untrusted_memory>", provider.LastPrompt);
        Assert.Empty(memory.Load().Tasks);
        Assert.Contains("режим инкогнито включён", result.Message);
    }

    [Fact]
    public async Task DeterministicHistoryCommandWorksWithoutTrustedRoot()
    {
        var store = new TaskEventStore(_eventPath);
        store.RecordObjective("run1", "подготовь alpha");
        store.RecordPlanned("run1", ["создай папку alpha"], plannerFallback: false);
        store.RecordFinished("run1", "done", 1, 1, 50);
        var orchestrator = new DeterministicCommandOrchestrator(new ToolDispatcher([new GetTaskHistoryToolAction(store)]));

        var result = await orchestrator.ExecuteAsync("что ты делал", trustedRoot: null, approval: null, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.Completed, result.Status);
        Assert.Contains("подготовь alpha", result.Steps[0].Result.UserFacingDetail);
    }

    [Fact]
    public async Task ConfirmationThenResumeKeepsOneRunAndFinalStatus()
    {
        var store = new TaskEventStore(_eventPath);
        var provider = new FakeReasoningProvider("[{\"instruction\":\"создай файл app.js\",\"tool\":\"create_file\",\"args\":{\"path\":\"app.js\",\"content\":\"alert(1)\"}}]");
        var orchestrator = CreateOrchestrator(store, provider);
        var first = await orchestrator.ExecuteAsync("подготовь frontend", _root, null, CancellationToken.None);
        Assert.Equal(AutonomousOrchestrationStatus.ConfirmationRequired, first.Status);
        var approval = new ToolApproval("create_file", first.PendingConfirmation!.ApprovalFingerprint!);

        var second = await orchestrator.ExecuteAsync("подготовь frontend", _root, approval, CancellationToken.None, first.Plan, first.PendingStepIndex!.Value, first.RunId);

        Assert.Equal(AutonomousOrchestrationStatus.Completed, second.Status);
        var runs = store.RecentRuns(5);
        var run = Assert.Single(runs);
        Assert.Equal(first.RunId, run.Id);
        Assert.Equal("done", run.Status);
    }

    [Fact]
    public void MalformedEventLinesAreSkippedAndSecretsInObjectivesAreRedacted()
    {
        File.WriteAllText(_eventPath, "{\"run_id\":1}\nnot-json\n");
        var store = new TaskEventStore(_eventPath);
        store.RecordObjective("run1", "создай файл с ключом sk-1234567890abcdef1234567890abcdef");
        store.RecordPlanned("run1", ["создай файл secret.txt"], plannerFallback: false);
        store.RecordFinished("run1", "done", 1, 1, 120);

        var runs = store.RecentRuns(5);

        var run = Assert.Single(runs);
        Assert.DoesNotContain("sk-1234567890", run.Objective);
        Assert.Contains("[REDACTED_SECRET]", run.Objective);
        Assert.Equal(2, store.ReadRecent(5).InvalidLines);
    }

    [Fact]
    public void RepeatedStepAttemptsKeepLatestStatusAndAccumulateActiveDuration()
    {
        var store = new TaskEventStore(_eventPath);
        store.RecordObjective("run1", "подготовь alpha");
        store.RecordPlanned("run1", ["создай файл alpha.txt"], plannerFallback: false);
        store.RecordStepFinished("run1", 1, 1, "create_file", "requires_confirmation", 20);
        store.RecordStepFinished("run1", 1, 1, "create_file", "success", 30, "файл существует");
        store.RecordFinished("run1", "done", 1, 1, 70);

        var step = Assert.Single(Assert.Single(store.ReadRecent(5).Runs).Steps);

        Assert.Equal("success", step.Status);
        Assert.Equal(50, step.DurationMs);
        Assert.Equal("файл существует", step.VerificationDetail);
    }


    [Fact]
    public void PlannedDependenciesSurviveBoundedAuditRead()
    {
        var store = new TaskEventStore(_eventPath);
        store.RecordObjective("run1", "сравни две области");
        store.RecordPlanned("run1", ["scan files", "scan folders"], plannerFallback: false, dependencies: new Dictionary<int, IReadOnlyList<int>>
        {
            [1] = [],
            [2] = [1],
        });

        var steps = Assert.Single(store.ReadRecent(5).Runs).Steps;

        Assert.Empty(steps[0].DependsOn!);
        Assert.Equal([1], steps[1].DependsOn);
    }

    [Fact]
    public void ExactTaskHistoryClearRejectsAppendedEventsAndThenDeletes()
    {
        var store = new TaskEventStore(_eventPath);
        store.RecordObjective("run1", "подготовь alpha");
        var fingerprint = store.CurrentFingerprint();

        store.RecordFinished("run1", "done", 0, 0, 5);

        Assert.False(store.ClearIfUnchanged(fingerprint));
        Assert.True(File.Exists(_eventPath));
        Assert.True(store.ClearIfUnchanged(store.CurrentFingerprint()));
        Assert.False(File.Exists(_eventPath));
        Assert.Equal("missing", store.CurrentFingerprint());
    }

    [Fact]
    public void ExactTaskHistoryClearCanDeleteOversizedUntrustedLog()
    {
        var store = new TaskEventStore(_eventPath);
        File.WriteAllText(_eventPath, new string('x', 2 * 1024 * 1024 + 1));

        var fingerprint = store.CurrentFingerprint();

        Assert.True(store.ClearIfUnchanged(fingerprint));
        Assert.False(File.Exists(_eventPath));
    }

    [Fact]
    public void OversizedUntrustedTaskLogIsReadOnlyFromBoundedTail()
    {
        var line = "{\"ts\":\"2026-01-01T00:00:00.0000000+00:00\",\"run_id\":\"run1\",\"kind\":\"objective_received\",\"objective\":\"подготовь alpha\"}\n";
        File.WriteAllText(_eventPath, string.Concat(Enumerable.Repeat(line, 14000)));
        var store = new TaskEventStore(_eventPath);

        var snapshot = store.ReadRecent(5);

        Assert.True(snapshot.Truncated);
        Assert.False(snapshot.ReadError);
        Assert.Single(snapshot.Runs);
        Assert.Equal(0, snapshot.InvalidLines);
    }

    private static AutonomousCommandOrchestrator CreateOrchestrator(TaskEventStore store, IReasoningProvider provider)
    {
        var files = new SafeTextFileStore();
        return new AutonomousCommandOrchestrator(new ToolDispatcher([
            new CreateFolderToolAction(), new CreateFileToolAction(), new ReadTextFileToolAction(files),
        ]), provider, store);
    }

    private sealed class FakeReasoningProvider(string response) : IReasoningProvider
    {
        public string LastPrompt { get; private set; } = string.Empty;
        public bool LastContainsMemoryContext { get; private set; }
        public ReasoningMode Mode => ReasoningMode.Api;
        public Task<ReasoningResponse> CompleteAsync(ReasoningRequest request, CancellationToken cancellationToken)
        {
            LastPrompt = request.Prompt;
            LastContainsMemoryContext = request.ContainsMemoryContext;
            return Task.FromResult(new ReasoningResponse(response, ReasoningMode.Api, "fake", true, 1, 1, 2, 0m));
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
