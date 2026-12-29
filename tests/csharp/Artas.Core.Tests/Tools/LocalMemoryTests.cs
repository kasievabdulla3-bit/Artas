using Artas.Core.Memory;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Artas.Infrastructure.Memory;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class LocalMemoryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "artas-memory-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public LocalMemoryTests()
    {
        Directory.CreateDirectory(_directory);
        _path = Path.Combine(_directory, "memory.json");
    }

    [Fact]
    public void FactsAreRedactedBoundedAndRecallable()
    {
        var store = new JsonLocalMemoryStore(_path);
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";

        Assert.True(store.RememberFact("Любимый редактор", "Rider; ключ " + secret));
        var context = store.RelevantContext("какой редактор мне нравится");
        var raw = File.ReadAllText(_path);

        Assert.Contains("Rider", context);
        Assert.Contains("Любимый редактор", context);
        Assert.DoesNotContain(secret, raw);
        Assert.Contains("[REDACTED_SECRET]", raw);
    }

    [Fact]
    public void RepeatedTaskObjectiveIsDedupedAndToolsAreWhitelisted()
    {
        var store = new JsonLocalMemoryStore(_path);

        store.RememberTask("подготовь проект alpha", false, 1, "csharp-autonomous", ["create_file", "bad tool!"]);
        store.RememberTask("подготовь проект alpha", true, 2, "csharp-autonomous", ["create_file", "read_text_file"]);

        var snapshot = store.Load();
        var task = Assert.Single(snapshot.Tasks);
        Assert.True(task.Success);
        Assert.Equal(2, task.Steps);
        Assert.Equal(["create_file", "read_text_file"], task.Tools);
    }

    [Fact]
    public void CorruptStoreGetsRedactedBackupOnlyAfterExactClear()
    {
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        File.WriteAllText(_path, "not-json " + secret);
        var store = new JsonLocalMemoryStore(_path);
        var approved = store.Load();

        Assert.False(store.RememberFact("editor", "Rider"));
        Assert.True(store.Clear(approved));

        var backup = File.ReadAllText(_path + ".corrupt-backup");
        Assert.DoesNotContain(secret, backup);
        Assert.Contains("[REDACTED_SECRET]", backup);
        Assert.Empty(store.Load().Facts);
    }


    [Fact]
    public void OversizedStoreIsBackedUpBoundedAndMemoryFileIsOwnerOnly()
    {
        using (var stream = new FileStream(_path, FileMode.Create, FileAccess.Write))
        {
            stream.SetLength(1024 * 1024 + 1);
        }

        var store = new JsonLocalMemoryStore(_path);
        var approved = store.Load();
        Assert.True(approved.IsCorrupt);
        Assert.False(store.RememberFact("editor", "Rider"));
        Assert.True(store.Clear(approved));

        var backup = new FileInfo(_path + ".corrupt-backup");
        Assert.True(backup.Exists);
        Assert.True(backup.Length <= 256 * 1024 + 256);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_path));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(backup.FullName));
        }
    }

    [Fact]
    public void RouterCoversMemoryCommandsWithoutModel()
    {
        AssertIntent("запомни любимый редактор: Rider", "remember_fact");
        AssertIntent("запомни что любимый редактор это Rider", "remember_fact");
        AssertIntent("запомни я люблю зелёный чай", "remember_fact");
        AssertIntent("что ты помнишь", "recall_memory");
        AssertIntent("забудь любимый редактор", "forget_fact");
        AssertIntent("очисти память", "clear_memory");
    }


    [Fact]
    public async Task DeterministicRememberAndRecallWorkWithoutTrustedRoot()
    {
        var store = new JsonLocalMemoryStore(_path);
        var orchestrator = new DeterministicCommandOrchestrator(new ToolDispatcher([
            new RememberFactToolAction(store), new RecallMemoryToolAction(store), new ForgetFactToolAction(store), new ClearMemoryToolAction(store),
        ]));

        var remembered = await orchestrator.ExecuteAsync("запомни любимый редактор: Rider", null, null, CancellationToken.None);
        var recalled = await orchestrator.ExecuteAsync("что ты помнишь", null, null, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.Completed, remembered.Status);
        Assert.Equal(CommandOrchestrationStatus.Completed, recalled.Status);
        Assert.Contains("любимый редактор", recalled.Steps[0].Result.UserFacingDetail);
        Assert.Contains("Rider", recalled.Steps[0].Result.UserFacingDetail);
    }

    [Fact]
    public async Task ForgetFactRequiresExactStateBoundApproval()
    {
        var store = new JsonLocalMemoryStore(_path);
        store.RememberFact("любимый редактор", "Rider");
        var action = new ForgetFactToolAction(store);
        var dispatcher = new ToolDispatcher([action]);
        var request = new ToolExecutionRequest(new FastIntent("forget_fact", new Dictionary<string, object?> { ["key"] = "любимый редактор" }, .96), null, null);

        var confirmation = await dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, confirmation.Status);
        Assert.True(store.Load().Facts.ContainsKey("любимый редактор"));
        var approved = new ToolExecutionRequest(new FastIntent("forget_fact", new Dictionary<string, object?> { ["key"] = "любимый редактор" }, .96), null, new ToolApproval("forget_fact", confirmation.ApprovalFingerprint!));
        var done = await dispatcher.ExecuteAsync(approved, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, done.Status);
        Assert.False(store.Load().Facts.ContainsKey("любимый редактор"));
    }

    [Fact]
    public void MemoryTimestampMillisecondsRoundTripExactly()
    {
        File.WriteAllText(_path, "{\"schema_version\":2,\"facts\":{\"editor\":{\"value\":\"Rider\",\"ts\":0.999}},\"tasks\":[]}");
        var store = new JsonLocalMemoryStore(_path);

        var fact = store.Load().Facts["editor"];

        Assert.Equal(999, fact.SavedAt.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void ExactFactUpdateAndDeleteRejectStaleSnapshots()
    {
        var store = new JsonLocalMemoryStore(_path);
        store.RememberFact("editor", "Rider");
        var original = store.Load().Facts["editor"];

        Assert.True(store.UpdateFact(original, "Emacs"));
        Assert.Equal("Emacs", store.Load().Facts["editor"].Value);
        Assert.False(store.UpdateFact(original, "Zed"));
        Assert.Equal("Emacs", store.Load().Facts["editor"].Value);
        Assert.False(store.ForgetFact(original));
        Assert.True(store.Load().Facts.ContainsKey("editor"));

        var current = store.Load().Facts["editor"];
        Assert.True(store.ForgetFact(current));
        Assert.False(store.Load().Facts.ContainsKey("editor"));
    }

    [Fact]
    public void ExactTaskDeleteRejectsReplacedTaskIdentity()
    {
        var store = new JsonLocalMemoryStore(_path);
        store.RememberTask("подготовь alpha", false, 1, "test", ["create_file"]);
        var original = store.Load().Tasks[0];

        store.RememberTask("подготовь alpha", true, 2, "test", ["create_file"]);

        Assert.False(store.ForgetTask(original));
        var current = Assert.Single(store.Load().Tasks);
        Assert.True(store.ForgetTask(current));
        Assert.Empty(store.Load().Tasks);
    }

    [Fact]
    public void ExactClearRejectsChangedSnapshot()
    {
        var store = new JsonLocalMemoryStore(_path);
        store.RememberFact("editor", "Rider");
        var approvedSnapshot = store.Load();

        store.RememberFact("project", "alpha");

        Assert.False(store.Clear(approvedSnapshot));
        Assert.Equal(2, store.Load().Facts.Count);
        Assert.True(store.Clear(store.Load()));
        Assert.Empty(store.Load().Facts);
    }

    [Fact]
    public async Task ClearMemoryRequiresExactStateBoundApproval()
    {
        var store = new JsonLocalMemoryStore(_path);
        store.RememberFact("editor", "Rider");
        store.RememberTask("подготовь alpha", true, 1, "test", ["create_file"]);
        var dispatcher = new ToolDispatcher([new ClearMemoryToolAction(store)]);
        var request = new ToolExecutionRequest(new FastIntent("clear_memory", new Dictionary<string, object?>(), .98), null, null);

        var confirmation = await dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, confirmation.Status);
        Assert.NotNull(confirmation.ConfirmationFacts);
        Assert.Equal(2, confirmation.ConfirmationFacts!.ItemCount);
        var approved = new ToolExecutionRequest(new FastIntent("clear_memory", new Dictionary<string, object?>(), .98), null, new ToolApproval("clear_memory", confirmation.ApprovalFingerprint!));
        var done = await dispatcher.ExecuteAsync(approved, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, done.Status);
        Assert.Empty(store.Load().Facts);
        Assert.Empty(store.Load().Tasks);
    }

    [Fact]
    public void SnapshotFingerprintIncludesTaskOrder()
    {
        var now = DateTimeOffset.UtcNow;
        var first = new LocalMemoryTask("first", true, 1, "local", [], now);
        var second = new LocalMemoryTask("second", true, 1, "local", [], now.AddMilliseconds(1));
        static LocalMemorySnapshot Snapshot(params LocalMemoryTask[] tasks) => new(new Dictionary<string, LocalMemoryFact>(), tasks);

        Assert.NotEqual(
            LocalMemoryFingerprint.ForSnapshot(Snapshot(first, second)),
            LocalMemoryFingerprint.ForSnapshot(Snapshot(second, first)));
    }

    [Fact]
    public void OverlongMemoryIsCorruptInsteadOfSilentlyTruncated()
    {
        var facts = string.Join(',', Enumerable.Range(0, 501).Select(index => "\"fact" + index + "\":{\"value\":\"value\",\"ts\":1}"));
        File.WriteAllText(_path, "{\"schema_version\":2,\"facts\":{" + facts + "},\"tasks\":[]}");
        var store = new JsonLocalMemoryStore(_path);

        var snapshot = store.Load();

        Assert.True(snapshot.IsCorrupt);
        Assert.Empty(snapshot.Facts);
    }

    [Fact]
    public void CorruptMemoryIsNotSilentlyOverwrittenByNormalWrites()
    {
        File.WriteAllText(_path, "not-json-one");
        var store = new JsonLocalMemoryStore(_path);

        Assert.False(store.RememberFact("editor", "Rider"));
        store.RememberTask("objective", true, 1, "test", []);

        Assert.Equal("not-json-one", File.ReadAllText(_path));
        Assert.True(store.Load().IsCorrupt);
    }

    [Fact]
    public async Task CorruptMemoryRecallDoesNotReportEmptyMemory()
    {
        File.WriteAllText(_path, "not-json-one");
        var store = new JsonLocalMemoryStore(_path);
        var action = new RecallMemoryToolAction(store);

        var result = await action.ExecuteAsync(new ToolExecutionRequest(new FastIntent("recall_memory", new Dictionary<string, object?>(), .98), null, null), CancellationToken.None);

        Assert.Contains("повреждён", result.UserFacingDetail);
        Assert.DoesNotContain("память пока пуста", result.UserFacingDetail);
    }

    [Fact]
    public void ExactCorruptClearRejectsChangedCorruptBytes()
    {
        File.WriteAllText(_path, "not-json-one");
        var store = new JsonLocalMemoryStore(_path);
        var approved = store.Load();
        Assert.NotNull(approved.CorruptContentFingerprint);

        File.WriteAllText(_path, "not-json-two");

        Assert.False(store.Clear(approved));
        Assert.True(store.Load().IsCorrupt);
        Assert.Equal("not-json-two", File.ReadAllText(_path));
    }

    [Fact]
    public async Task CorruptMemoryClearRequiresApprovalAndCreatesRedactedBackup()
    {
        var secret = "sk-2222222222bbbbbbbbbbbbbbbb";
        await File.WriteAllTextAsync(_path, "not-json " + secret);
        var store = new JsonLocalMemoryStore(_path);
        var dispatcher = new ToolDispatcher([new ClearMemoryToolAction(store)]);
        var request = new ToolExecutionRequest(new FastIntent("clear_memory", new Dictionary<string, object?>(), .98), null, null);

        var confirmation = await dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, confirmation.Status);
        Assert.Contains("повреждённый", confirmation.Message);
        Assert.NotNull(confirmation.ConfirmationFacts);
        Assert.Null(confirmation.ConfirmationFacts!.ItemCount);
        Assert.Contains("резервную копию", confirmation.ConfirmationFacts.ConsequenceSummary);
        var approved = new ToolExecutionRequest(new FastIntent("clear_memory", new Dictionary<string, object?>(), .98), null, new ToolApproval("clear_memory", confirmation.ApprovalFingerprint!));
        var done = await dispatcher.ExecuteAsync(approved, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, done.Status);
        Assert.False(store.Load().IsCorrupt);
        var backup = await File.ReadAllTextAsync(_path + ".corrupt-backup");
        Assert.DoesNotContain(secret, backup);
    }

    private static void AssertIntent(string command, string tool)
    {
        var intents = DeterministicRouter.Match(command);
        var intent = Assert.Single(intents!);
        Assert.Equal(tool, intent.Tool);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
