using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class CompareFilesToolTests
{
    [Fact]
    public async Task IdenticalFilesAreExactlyEqualBySha256()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "a.txt"), "one\ntwo\n");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "b.txt"), "one\ntwo\n");
            var result = await Execute(rootPath, "a.txt", "b.txt");

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("exactly identical by stable full SHA-256", result.Message, StringComparison.Ordinal);
            Assert.Contains("a.txt", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.Contains("b.txt", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task DifferentTextShowsExactVerdictAndLineDiff()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "a.txt"), "one\ntwo\nthree\n");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "b.txt"), "one\nTWO\nthree\n");
            var result = await Execute(rootPath, "a.txt", "b.txt");

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("differ by content", result.Message, StringComparison.Ordinal);
            Assert.Contains("- line 2: two", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.Contains("+ line 2: TWO", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task DifferentSizesAreExactDifferenceWithoutHashing()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "a.txt"), "short");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "b.txt"), "much longer");
            var result = await Execute(rootPath, "a.txt", "b.txt");

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("differ by size", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task DifferentPdfsExposeBoundedExtractedTextDiffEvidence()
    {
        var rootPath = NewRoot();
        try
        {
            SimplePdfTestFile.Write(Path.Combine(rootPath, "before.pdf"), "before quarterly PDF text");
            SimplePdfTestFile.Write(Path.Combine(rootPath, "after.pdf"), "after! quarterly PDF text");
            var result = await Execute(rootPath, "before.pdf", "after.pdf");

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("differ by content", result.Message, StringComparison.Ordinal);
            Assert.Contains("before quarterly PDF text", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.Contains("after! quarterly PDF text", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SecretLinesAreRedactedInDiffEvidence()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "a.txt"), "password=abcdefgh123\n");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "b.txt"), "nothing\n");
            var result = await Execute(rootPath, "a.txt", "b.txt");

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.DoesNotContain("abcdefgh123", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.Contains("[REDACTED_SECRET]", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task CredentialPathsAreBlocked()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "a.txt"), "one");
            await File.WriteAllTextAsync(Path.Combine(rootPath, ".env"), "TOKEN=secret");
            var result = await Execute(rootPath, "a.txt", ".env");

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
            Assert.Contains("secret", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SamePathIsBlockedAsUnnecessary()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "a.txt"), "one");
            var result = await Execute(rootPath, "a.txt", "a.txt");

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
            Assert.Contains("same file", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static async Task<ToolExecutionResult> Execute(string rootPath, string left, string right)
    {
        var dispatcher = new ToolDispatcher([new CompareFilesToolAction()]);
        var request = new ToolExecutionRequest(
            new FastIntent("compare_files", new Dictionary<string, object?> { ["left"] = left, ["right"] = right }, 1),
            TrustedRoot.Create(rootPath),
            null);
        return await dispatcher.ExecuteAsync(request, CancellationToken.None);
    }

    private static string NewRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-compare-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
