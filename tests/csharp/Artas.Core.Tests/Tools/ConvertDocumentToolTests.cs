using System.IO.Compression;
using System.Text;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using UglyToad.PdfPig;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ConvertDocumentToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-convert-tools-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;
    private readonly ToolDispatcher _dispatcher;

    public ConvertDocumentToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
        _dispatcher = new ToolDispatcher([new ConvertDocumentToolAction()]);
    }

    [Fact]
    public void PdfTextWriterCreatesStructurallyReadableCyrillicPdf()
    {
        var path = Path.Combine(_rootPath, "created.pdf");
        PdfTextDocumentWriter.Write(path, "Привет PDF\nSecond line with a reasonably long wrapping probe");

        PdfTextDocumentWriter.VerifyReadableText(path, "Привет PDF\nSecond line with a reasonably long wrapping probe");
        Assert.True(new FileInfo(path).Length > 500);
    }

    [Fact]
    public async Task TxtToPdfCreatesValidCyrillicPdfWithoutOverwrite()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "pdf-source.txt"), "Привет PDF conversion\nSecond line for text extraction", Encoding.UTF8);

        var result = await ExecuteAsync(Args("source", "pdf-source.txt", "target_format", "pdf"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var output = Path.Combine(_rootPath, "pdf-source.pdf");
        Assert.True(new FileInfo(output).Length > 500);
        using var document = PdfDocument.Open(output);
        var extracted = string.Join('\n', document.GetPages().Select(page => page.Text));
        Assert.Contains("Привет PDF conversion", extracted);
        Assert.Contains("Second line for text extraction", extracted);
    }

    [Fact]
    public void PdfTextWriterWrapsLongLinesAcrossBoundedPages()
    {
        var path = Path.Combine(_rootPath, "long.pdf");
        var content = string.Join('\n', Enumerable.Range(1, 70).Select(index => $"строка {index} " + string.Concat(Enumerable.Repeat("verylongpdfwrappingtoken ", 12))));

        PdfTextDocumentWriter.Write(path, content);
        PdfTextDocumentWriter.VerifyReadableText(path, content);

        using var document = PdfDocument.Open(path);
        Assert.True(document.NumberOfPages > 1);
        Assert.Contains("verylongpdfwrappingtoken", string.Join('\n', document.GetPages().Select(page => page.Text)));
    }

    [Fact]
    public async Task TxtToDocxCreatesValidOpenXmlAndPreservesSource()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "notes.txt"), "hello\nмир", Encoding.UTF8);

        var result = await ExecuteAsync(Args("source", "notes.txt", "target_format", "docx"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("hello\nмир", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt"), Encoding.UTF8));
        var output = Path.Combine(_rootPath, "notes.docx");
        using (var archive = ZipFile.OpenRead(output))
        {
            Assert.NotNull(archive.GetEntry("word/document.xml"));
        }

        using var document = WordprocessingDocument.Open(output, false);
        Assert.Empty(new OpenXmlValidator().Validate(document));
        Assert.Contains("мир", document.MainDocumentPart!.Document!.InnerText);
    }

    [Fact]
    public async Task DocxToTxtExtractsDocumentTextWithoutOverwrite()
    {
        var create = new CreateFileToolAction();
        var created = await create.ExecuteAsync(new ToolExecutionRequest(new FastIntent("create_file", Args("path", "report.docx", "content", "first line\nвторая строка"), .95), _root, null), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, created.Status);
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "existing.txt"), "keep", Encoding.UTF8);

        var collision = await ExecuteAsync(Args("source", "report.docx", "target_format", "txt", "destination", "existing.txt"));
        Assert.Equal(ToolExecutionStatus.Blocked, collision.Status);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(_rootPath, "existing.txt"), Encoding.UTF8));

        var result = await ExecuteAsync(Args("source", "report.docx", "target_format", "txt", "destination", "converted/plain.txt"));
        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("first line\nвторая строка", await File.ReadAllTextAsync(Path.Combine(_rootPath, "converted/plain.txt"), Encoding.UTF8));
    }

    [Fact]
    public async Task TxtToRtfWritesValidAsciiUnicodeRtf()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "unicode.txt"), "Привет\tмир\nemoji 😀", Encoding.UTF8);

        var result = await ExecuteAsync(Args("source", "unicode.txt", "target_format", "rtf"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(_rootPath, "unicode.rtf"));
        Assert.DoesNotContain(bytes, value => value > 127);
        var rtf = Encoding.ASCII.GetString(bytes);
        Assert.StartsWith("{\\rtf1", rtf);
        Assert.Contains("\\tab", rtf);
        Assert.Contains("\\u1055?", rtf);
    }

    [Fact]
    public async Task PdfInputExtractsRealTextIntoTxtWithoutOverwrite()
    {
        SimplePdfTestFile.Write(Path.Combine(_rootPath, "report.pdf"), "Hello PDF conversion");

        var result = await ExecuteAsync(Args("source", "report.pdf", "target_format", "txt"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("Hello PDF conversion", (await File.ReadAllTextAsync(Path.Combine(_rootPath, "report.txt"), Encoding.UTF8)).Trim());
        Assert.True(new FileInfo(Path.Combine(_rootPath, "report.pdf")).Length > 100);
    }

    [Fact]
    public async Task CompressedRealWorldPdfInputExtractsText()
    {
        SimplePdfTestFile.WriteCompressedAsciiPdf(Path.Combine(_rootPath, "compressed.pdf"));

        var result = await ExecuteAsync(Args("source", "compressed.pdf", "target_format", "txt"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("Hello compressed PDF conversion", (await File.ReadAllTextAsync(Path.Combine(_rootPath, "compressed.txt"), Encoding.UTF8)).Trim());
    }

    [Fact]
    public async Task MalformedPdfInputIsHonestlyBlockedInsteadOfMisread()
    {
        await File.WriteAllBytesAsync(Path.Combine(_rootPath, "scan.pdf"), [0x25, 0x50, 0x44, 0x46]);

        var result = await ExecuteAsync(Args("source", "scan.pdf", "target_format", "txt"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "scan.txt")));
    }

    [Fact]
    public async Task PdfWithoutExtractableTextDoesNotCreateEmptyConversion()
    {
        SimplePdfTestFile.Write(Path.Combine(_rootPath, "empty.pdf"), string.Empty);

        var result = await ExecuteAsync(Args("source", "empty.pdf", "target_format", "txt"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Contains("no extractable text", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_rootPath, "empty.txt")));
    }

    [Fact]
    public async Task MisleadingTargetExtensionIsRejected()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "notes.txt"), "hello", Encoding.UTF8);

        var result = await ExecuteAsync(Args("source", "notes.txt", "target_format", "docx", "destination", "notes.txt"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_rootPath, "notes.txt"), Encoding.UTF8));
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

    private Task<ToolExecutionResult> ExecuteAsync(IReadOnlyDictionary<string, object?> arguments) =>
        _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("convert_document", arguments, .95), _root, null), CancellationToken.None);

    private static Dictionary<string, object?> Args(params object?[] values)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < values.Length; i += 2)
        {
            result[(string)values[i]!] = values[i + 1];
        }

        return result;
    }
}
