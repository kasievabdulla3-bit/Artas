using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class CompareFoldersToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-compare-folders-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;

    public CompareFoldersToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
    }

    [Fact]
    public async Task IdenticalTreesMatchByVerifiedStructureAndContent()
    {
        await WriteTree("left", ("a.txt", "same"), ("nested/b.txt", "data"));
        await WriteTree("right", ("a.txt", "same"), ("nested/b.txt", "data"));

        var result = await new CompareFoldersToolAction().ExecuteAsync(Request("left", "right"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("fully verified structure and file content", result.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContentOnlyAndStructuralDifferencesAreReported()
    {
        await WriteTree("left", ("same.txt", "aaaa"), ("only.txt", "only"));
        await WriteTree("right", ("same.txt", "bbbb"), ("other.txt", "other"));

        var result = await new CompareFoldersToolAction().ExecuteAsync(Request("left", "right"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("folder trees differ", result.UserFacingDetail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("different content: same.txt", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("only in first: only.txt", result.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SymlinksAreComparedAsLinksWithoutTraversal()
    {
        await WriteTree("left", ("target.txt", "target"));
        await WriteTree("right", ("target.txt", "target"));
        File.CreateSymbolicLink(Path.Combine(_rootPath, "left/link"), Path.Combine(_rootPath, "left/target.txt"));
        File.CreateSymbolicLink(Path.Combine(_rootPath, "right/link"), Path.Combine(_rootPath, "right/target.txt"));

        var result = await new CompareFoldersToolAction().ExecuteAsync(Request("left", "right"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("metadata/links 1", result.UserFacingDetail, StringComparison.Ordinal);
    }


    [Fact]
    public async Task SpecialFilesAreUnverifiedInsteadOfBlockingReads()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(_rootPath, "left"));
        Directory.CreateDirectory(Path.Combine(_rootPath, "right"));
        CreateFifo(Path.Combine(_rootPath, "left/pipe"));
        CreateFifo(Path.Combine(_rootPath, "right/pipe"));

        var result = await new CompareFoldersToolAction().ExecuteAsync(Request("left", "right"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("equality cannot be proven", result.UserFacingDetail, StringComparison.Ordinal);
    }

    private async Task WriteTree(string name, params (string Relative, string Content)[] files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(_rootPath, name, file.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, file.Content);
        }
    }


    private static void CreateFifo(string path)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/mkfifo") { ArgumentList = { path } })!;
        Assert.True(process.WaitForExit(2000));
        Assert.Equal(0, process.ExitCode);
    }

    private ToolExecutionRequest Request(string left, string right) =>
        new(new FastIntent("compare_folders", new Dictionary<string, object?> { ["left"] = left, ["right"] = right, ["limit"] = 8 }, .95), _root, null);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_rootPath, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
