using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class SearchTextToolTests
{
    [Fact]
    public async Task PlainTextSearchReturnsLineNumberAndSnippet()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "notes.txt"), "first line\nsecond target line\nthird");
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "target"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Equal([Path.Combine(rootPath, "notes.txt")], result.OutputPaths);
            Assert.Contains("line 2: second target line", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task SearchSnippetsRedactSecrets()
    {
        var rootPath = NewRoot();
        try
        {
            const string secret = "sk-abcdefghijklmnopqrstuvwxyz1234567890";
            await File.WriteAllTextAsync(Path.Combine(rootPath, "notes.txt"), "token context " + secret);
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "context"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("[REDACTED_SECRET]", result.UserFacingDetail, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task RtfTextIsSearchableWithoutExecutingEmbeddedDestinations()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "doc.rtf"), @"{\rtf1\ansi{\fonttbl{\f0 Arial}}hello\par target rtf line}");
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "target"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("target rtf line", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }


    [Fact]
    public async Task RtfUnicodeEscapesAreDecoded()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "unicode.rtf"), @"{\rtf1\ansi target \u1055?\u1088?\u1080?\u1074?\u1077?\u1090?}");
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "Привет"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("Привет", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task OpenXmlDocumentTextIsSearchable()
    {
        var rootPath = NewRoot();
        try
        {
            var dispatcher = CreateDispatcher();
            var created = await dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("create_file", new Dictionary<string, object?> { ["path"] = "report.docx", ["content"] = "quarterly target phrase" }, 1), TrustedRoot.Create(rootPath), null), CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, created.Status);

            var result = await dispatcher.ExecuteAsync(Request(rootPath, "target phrase"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("quarterly target phrase", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task PdfTextIsSearchableWithinBoundedExtraction()
    {
        var rootPath = NewRoot();
        try
        {
            SimplePdfTestFile.Write(Path.Combine(rootPath, "report.pdf"), "quarterly PDF target phrase");
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "PDF target"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("quarterly PDF target phrase", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task BinaryAndSensitiveFilesAreNotReadAsText()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(rootPath, "binary.dat"), [0, 1, 2, 3]);
            await File.WriteAllTextAsync(Path.Combine(rootPath, ".env"), "target=secret");
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "target"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("Text was not found", result.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret", result.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task NoMatchIsTruthfulAndDoesNotClaimExhaustivenessWhenScanIsBounded()
    {
        var rootPath = NewRoot();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "notes.txt"), "ordinary text");
            var result = await CreateDispatcher().ExecuteAsync(Request(rootPath, "missing"), CancellationToken.None);

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            Assert.Contains("within the bounded scan", result.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static ToolDispatcher CreateDispatcher() => new([new SearchTextInFilesToolAction(), new CreateFileToolAction()]);

    private static ToolExecutionRequest Request(string rootPath, string query) =>
        new(new FastIntent("search_text_in_files", new Dictionary<string, object?> { ["query"] = query, ["folder"] = ".", ["limit"] = 10 }, 1), TrustedRoot.Create(rootPath), null);

    private static string NewRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "artas-text-search-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
