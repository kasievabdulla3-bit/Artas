using System.Text;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using UglyToad.PdfPig;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class ConvertFolderDocumentsToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-batch-convert-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;
    private readonly ToolDispatcher _dispatcher;

    public ConvertFolderDocumentsToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
        _dispatcher = new ToolDispatcher([new ConvertFolderDocumentsToolAction(), new ConvertDocumentToolAction()]);
    }

    [Fact]
    public async Task BatchConversionRequiresApprovalAndSkipsOccupiedTargets()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "batch"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "batch/a.txt"), "alpha", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "batch/b.txt"), "bravo", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "batch/a.rtf"), "occupied", Encoding.UTF8);

        var request = Request(Args("folder", "batch", "source_format", "txt", "target_format", "rtf", "limit", 20));
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("convert_folder_documents", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "batch/b.rtf")));
        Assert.Equal("occupied", await File.ReadAllTextAsync(Path.Combine(_rootPath, "batch/a.rtf"), Encoding.UTF8));
        Assert.Equal("alpha", await File.ReadAllTextAsync(Path.Combine(_rootPath, "batch/a.txt"), Encoding.UTF8));
        Assert.Contains("occupied targets skipped", result.UserFacingDetail);
    }

    [Fact]
    public async Task ApprovalIsInvalidatedWhenSelectedInputChanges()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "changing"));
        var input = Path.Combine(_rootPath, "changing/a.txt");
        await File.WriteAllTextAsync(input, "alpha", Encoding.UTF8);
        var request = Request(Args("folder", "changing", "source_format", "txt", "target_format", "rtf", "limit", 20));
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        await Task.Delay(20);
        await File.WriteAllTextAsync(input, "changed content", Encoding.UTF8);
        var second = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("convert_folder_documents", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, second.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "changing/a.rtf")));
    }

    [Fact]
    public async Task BatchConversionAcceptsPdfInputWithoutOverwrite()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "pdfs"));
        SimplePdfTestFile.Write(Path.Combine(_rootPath, "pdfs/input.pdf"), "batch PDF text");

        var request = Request(Args("folder", "pdfs", "source_format", "pdf", "target_format", "txt", "limit", 20));
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("convert_folder_documents", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("batch PDF text", (await File.ReadAllTextAsync(Path.Combine(_rootPath, "pdfs/input.txt"), Encoding.UTF8)).Trim());
    }

    [Fact]
    public async Task SameFormatIsBlockedAndPdfOutputCreatesReadablePdfs()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "blocked"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "blocked/a.txt"), "alpha PDF batch", Encoding.UTF8);

        var same = await _dispatcher.ExecuteAsync(Request(Args("folder", "blocked", "source_format", "txt", "target_format", "txt", "limit", 20)), CancellationToken.None);
        var request = Request(Args("folder", "blocked", "source_format", "txt", "target_format", "pdf", "limit", 20));
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("convert_folder_documents", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, same.Status);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        using var document = PdfDocument.Open(Path.Combine(_rootPath, "blocked/a.pdf"));
        Assert.Contains("alpha PDF batch", string.Join('\n', document.GetPages().Select(page => page.Text)));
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

    private ToolExecutionRequest Request(IReadOnlyDictionary<string, object?> arguments) =>
        new(new FastIntent("convert_folder_documents", arguments, .95), _root, null);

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
