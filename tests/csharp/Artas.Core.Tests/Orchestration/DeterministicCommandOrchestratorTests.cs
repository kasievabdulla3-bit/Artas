using Artas.Core.Paths;
using Artas.Core.Tools;
using Artas.Execution.Orchestration;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;
using Xunit;

namespace Artas.Core.Tests.Orchestration;

public sealed class DeterministicCommandOrchestratorTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-orchestrator-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;
    private readonly DeterministicCommandOrchestrator _orchestrator;

    public DeterministicCommandOrchestratorTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
        var files = new SafeTextFileStore();
        _orchestrator = new DeterministicCommandOrchestrator(new ToolDispatcher([
            new CreateFolderToolAction(), new CreateFileToolAction(), new ReadTextFileToolAction(files), new ListDirectoryToolAction(),
            new AppendFileToolAction(files), new ReplaceInFileToolAction(files), new CopyPathToolAction(), new MovePathToolAction(), new DeletePathToolAction(),
        ]));
    }

    [Fact]
    public async Task NumberedSearchOpensOnlyAnExistingResultFromThisConversation()
    {
        var launcher = new RecordingLauncher();
        var service = new DeterministicCommandOrchestrator(new ToolDispatcher([
            new SearchFilesToolAction(), new OpenFileToolAction(launcher)
        ]));
        var root = _root.ForOperator([_rootPath]).ForConversation("one");
        foreach (var name in new[] { "winter1.txt", "winter2.txt" })
            await File.WriteAllTextAsync(Path.Combine(_rootPath, name), "test");

        var search = await service.ExecuteAsync("Джарвис, можешь найти файлы winter?", root, null, CancellationToken.None);
        Assert.Equal(CommandOrchestrationStatus.Completed, search.Status);
        var matches = Assert.Single(search.Steps).Result;
        Assert.Equal(2, matches.OutputPaths!.Count);
        Assert.Contains("2. ", matches.UserFacingDetail);
        var other = await service.ExecuteAsync("открой второй", root.ForConversation("two"), null, CancellationToken.None);
        Assert.Equal(CommandOrchestrationStatus.Blocked, other.Status);
        var invalid = await service.ExecuteAsync("открой номер 3", root, null, CancellationToken.None);
        Assert.Equal(CommandOrchestrationStatus.Blocked, invalid.Status);
        Assert.Null(launcher.Opened);
        var open = await service.ExecuteAsync("открой второй из найденных", root, null, CancellationToken.None);
        Assert.Equal(CommandOrchestrationStatus.Completed, open.Status);
        Assert.Equal(matches.OutputPaths[1], launcher.Opened);
    }

    private sealed class RecordingLauncher : IDesktopLauncher
    {
        public bool CanOpenUrls => false;
        public bool CanOpenPaths => true;
        public string? Opened { get; private set; }
        public string? ResolveApplication(string name) => null;
        public void OpenPath(string path) => Opened = path;
        public void OpenUrl(Uri uri) => throw new NotSupportedException();
        public void LaunchApplication(string path) => throw new NotSupportedException();
        public void LaunchApplication(string path, IReadOnlyList<string> args, string? directory) => throw new NotSupportedException();
    }

    [Fact]
    public async Task OrdinaryQuestionDoesNotPretendToExecute()
    {
        var result = await _orchestrator.ExecuteAsync("что такое квантовая запутанность?", _root, null, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.NotDeterministic, result.Status);
        Assert.Empty(result.Steps);
    }

    [Fact]
    public async Task CreateFolderAndFileSequenceExecutesInOrder()
    {
        var result = await _orchestrator.ExecuteAsync("создай папку alpha затем создай файл alpha/notes.txt с текстом hello", _root, null, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.Completed, result.Status);
        Assert.Equal(2, result.Steps.Count);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_rootPath, "alpha/notes.txt")));
    }

    [Fact]
    public async Task ConfirmationStopsSequenceBeforeMutation()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "delete-me.txt"), "x");

        var result = await _orchestrator.ExecuteAsync("удали файл delete-me.txt", _root, null, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.ConfirmationRequired, result.Status);
        Assert.NotNull(result.PendingConfirmation?.ApprovalFingerprint);
        Assert.True(File.Exists(Path.Combine(_rootPath, "delete-me.txt")));
    }

    [Fact]
    public async Task ConfirmationApprovalAppliesOnlyToPendingStep()
    {
        const string command = "создай файл delete-me.txt с текстом x затем удали файл delete-me.txt";
        var first = await _orchestrator.ExecuteAsync(command, _root, null, CancellationToken.None);
        Assert.Equal(CommandOrchestrationStatus.ConfirmationRequired, first.Status);
        var approval = new ToolApproval("delete_path", first.PendingConfirmation!.ApprovalFingerprint!);

        var second = await _orchestrator.ExecuteAsync(command, _root, approval, CancellationToken.None, first.PendingStepIndex!.Value);

        Assert.Equal(CommandOrchestrationStatus.Completed, second.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "delete-me.txt")));
    }

    [Fact]
    public async Task ApprovalAllowsPendingMutation()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "delete-me.txt"), "x");
        var first = await _orchestrator.ExecuteAsync("удали файл delete-me.txt", _root, null, CancellationToken.None);
        var approval = new ToolApproval("delete_path", first.PendingConfirmation!.ApprovalFingerprint!);

        var second = await _orchestrator.ExecuteAsync("удали файл delete-me.txt", _root, approval, CancellationToken.None);

        Assert.Equal(CommandOrchestrationStatus.Completed, second.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "delete-me.txt")));
    }

    [Theory]
    [InlineData("outside.txt")]
    [InlineData("outside-copy.txt")]
    public async Task PathEscapeFailsClosed(string outside)
    {
        var result = await _orchestrator.ExecuteAsync($"создай файл ../{outside} с текстом bad", _root, null, CancellationToken.None);

        Assert.True(result.Status is CommandOrchestrationStatus.Blocked or CommandOrchestrationStatus.Failed, result.Status.ToString());
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_rootPath)!, outside)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, recursive: true);
        }
    }
}
