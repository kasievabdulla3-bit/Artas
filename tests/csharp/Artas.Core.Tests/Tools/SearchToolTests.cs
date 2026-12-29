using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SearchToolTests
{
    [Fact]
    public async Task SearchFilesFindsMatchingFileInsideExplicitTrustedFolder()
    {
        var rootPath = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(rootPath, "nested"));
            var hit = Path.Combine(rootPath, "nested", " quarterly-report.txt");
            await File.WriteAllTextAsync(hit, "x");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "nested", "other.txt"), "x");
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "report", "nested"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal([hit], result.OutputPaths);
            Assert.Contains(hit, result.UserFacingDetail, StringComparison.Ordinal);
            Assert.DoesNotContain("other.txt", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SearchRanksExactAndPrefixMatchesBeforeSubstringMatches()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "mynotes.txt"), "substring");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "notes.txt"), "exact");
            var dispatcher = CreateDispatcher();

            var exact = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "notes.txt", "."), CancellationToken.None);
            var prefix = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "notes", "."), CancellationToken.None);

            Assert.Equal(Path.Combine(rootPath, "notes.txt"), exact.OutputPaths?[0]);
            Assert.Equal(Path.Combine(rootPath, "notes.txt"), prefix.OutputPaths?[0]);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ExtensionSearchUsesExactSuffixInsteadOfSubstring()
    {
        var rootPath = NewRoot();
        try
        {
            var pdf = Path.Combine(rootPath, "report.pdf");
            await File.WriteAllTextAsync(pdf, "x");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "report.pdfx"), "x");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "pdf-notes.txt"), "x");
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, ".pdf", "."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal([pdf], result.OutputPaths);
            Assert.True(result.OutputIsComplete);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SearchFoldersFindsOnlyDirectories()
    {
        var rootPath = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(rootPath, "alpha-project"));
            await File.WriteAllTextAsync(Path.Combine(rootPath, "alpha-file.txt"), "x");
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_folders", rootPath, "alpha", "."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("alpha-project", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.DoesNotContain("alpha-file.txt", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SearchSkipsSensitiveEntries()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "report.env"), "safe-looking but blocked");
            await File.WriteAllTextAsync(Path.Combine(rootPath, ".env-report"), "secret=x");
            Directory.CreateDirectory(Path.Combine(rootPath, ".ssh-report"));
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "report", "."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.DoesNotContain("report.env", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.DoesNotContain(".env-report", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SearchDoesNotFollowSymlinkedDirectories()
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
            await File.WriteAllTextAsync(Path.Combine(outside, "target", "report-outside.txt"), "x");
            Directory.CreateSymbolicLink(Path.Combine(rootPath, "linked"), Path.Combine(outside, "target"));
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "report", "."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.DoesNotContain("report-outside.txt", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.Contains("Пропущено", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task SearchOutputSanitizesControlAndFormatCharactersInNames()
    {
        var rootPath = NewRoot();
        try
        {
            var name = OperatingSystem.IsWindows() ? "report\u202E\u200Devil.txt" : "report\n\u202Eevil.txt";
            await File.WriteAllTextAsync(Path.Combine(rootPath, name), "x");
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "report", "."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            if (!OperatingSystem.IsWindows())
            {
                Assert.DoesNotContain('\n', result.UserFacingDetail!);
                Assert.Contains('⏎', result.UserFacingDetail!);
            }

            Assert.DoesNotContain('\u202e', result.UserFacingDetail!);
            Assert.DoesNotContain('\u200d', result.UserFacingDetail!);
            Assert.Contains('�', result.UserFacingDetail!);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Theory]
    [InlineData("x")]
    [InlineData("bad\nquery")]
    public async Task InvalidQueriesAreBlocked(string query)
    {
        var rootPath = NewRoot();
        try
        {
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, query, "."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ExplicitFolderCannotEscapeTrustedRoot()
    {
        var rootPath = NewRoot();
        try
        {
            var dispatcher = CreateDispatcher();

            var result = await dispatcher.ExecuteAsync(Request("search_files", rootPath, "report", ".."), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static ToolDispatcher CreateDispatcher() => new([new SearchFilesToolAction(), new SearchFoldersToolAction()]);

    private static ToolExecutionRequest Request(string tool, string rootPath, string query, string folder) =>
        new(new FastIntent(tool, new Dictionary<string, object?> { ["query"] = query, ["folder"] = folder }, 1), TrustedRoot.Create(rootPath), null);

    private static string NewRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
