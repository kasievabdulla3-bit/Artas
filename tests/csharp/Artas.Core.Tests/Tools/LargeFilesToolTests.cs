using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class LargeFilesToolTests
{
    [Fact]
    public async Task LargeFilesAreSortedAndFormatted()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(rootPath, "small.bin"), new byte[10]);
            await File.WriteAllBytesAsync(Path.Combine(rootPath, "large.bin"), new byte[2048]);
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal(Path.Combine(rootPath, "large.bin"), result.OutputPaths?[0]);
            var detail = result.UserFacingDetail!;
            Assert.Contains("large.bin", detail, StringComparison.Ordinal);
            Assert.Contains("2.0 KB", detail, StringComparison.Ordinal);
            Assert.True(detail.IndexOf("large.bin", StringComparison.Ordinal) < detail.IndexOf("small.bin", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task TopLevelFolderSizesAggregateNestedFilesOnly()
    {
        var rootPath = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(rootPath, "media", "nested"));
            await File.WriteAllBytesAsync(Path.Combine(rootPath, "media", "nested", "a.bin"), new byte[1024]);
            await File.WriteAllBytesAsync(Path.Combine(rootPath, "media", "b.bin"), new byte[1024]);
            await File.WriteAllBytesAsync(Path.Combine(rootPath, "root.bin"), new byte[512]);
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains(Path.Combine(rootPath, "media") + " — 2.0 KB", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.Combine(rootPath, "root.bin") + " —", result.UserFacingDetail!.Split("Largest top-level folders")[^1], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SymlinkedDirectoriesDoNotContributeOutsideFiles()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var rootPath = NewRoot();
        var outside = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(outside, "target"));
            await File.WriteAllBytesAsync(Path.Combine(outside, "target", "large.bin"), new byte[4096]);
            Directory.CreateSymbolicLink(Path.Combine(rootPath, "linked"), Path.Combine(outside, "target"));
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.DoesNotContain("large.bin", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    private static ToolDispatcher CreateDispatcher() => new([new FindLargeFilesToolAction()]);

    private static ToolExecutionRequest Request(string rootPath) =>
        new(new FastIntent("find_large_files", new Dictionary<string, object?> { ["folder"] = ".", ["limit"] = 10 }, 1), TrustedRoot.Create(rootPath), null);

    private static string NewRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-large-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
