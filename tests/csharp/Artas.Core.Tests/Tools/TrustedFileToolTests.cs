using System.IO.Compression;
using System.Text;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using Artas.Infrastructure.Files;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using UglyToad.PdfPig;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class TrustedFileToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-file-tools-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;
    private readonly ToolDispatcher _dispatcher;
    private readonly KnownFolderTestEnvironment _knownFolders;

    public TrustedFileToolTests(KnownFolderTestEnvironment knownFolders)
    {
        _knownFolders = knownFolders;
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
        var files = new SafeTextFileStore();
        _dispatcher = new ToolDispatcher([
            new CreateFolderToolAction(),
            new CreateFileToolAction(),
            new ReadTextFileToolAction(files),
            new ListDirectoryToolAction(),
            new AppendFileToolAction(files),
            new ReplaceInFileToolAction(files),
            new CopyPathToolAction(),
            new MovePathToolAction(),
            new DeletePathToolAction(),
            new CreateArchiveToolAction(),
            new ExtractArchiveToolAction(),
        ]);
    }

    [Fact]
    public async Task DesktopAliasFileLifecycleWorksWithoutProjectRoot()
    {
        Assert.True(KnownUserFolders.TryResolveKnownFolder("desktop", out var desktop));
        Assert.StartsWith(_knownFolders.Root, desktop, StringComparison.OrdinalIgnoreCase);
        var createdDesktop = !Directory.Exists(desktop);
        if (createdDesktop)
        {
            Directory.CreateDirectory(desktop!);
        }

        var name = "artas-desktop-e2e-" + Guid.NewGuid().ToString("N") + ".txt";
        var alias = "рабочий стол/" + name;
        var fullPath = Path.Combine(desktop!, name);
        try
        {
            var created = await _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("create_file", Args("path", alias, "content", "alpha"), .95), null, null), CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, created.Status);
            Assert.True(File.Exists(fullPath));

            var appended = await _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("append_file", Args("path", alias, "content", "beta"), .95), null, null), CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, appended.Status);

            var read = await _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("read_text_file", Args("path", alias), .95), null, null), CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, read.Status);
            Assert.Contains("alpha", read.UserFacingDetail, StringComparison.Ordinal);
            Assert.Contains("beta", read.UserFacingDetail, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            if (createdDesktop && Directory.Exists(desktop) && !Directory.EnumerateFileSystemEntries(desktop!).Any())
            {
                Directory.Delete(desktop!);
            }
        }
    }

    [Fact]
    public async Task DirectUserCanUseExplicitSafeAbsolutePathOutsideProjectButAutonomousCannotUseSystemPath()
    {
        var external = Path.Combine(Path.GetTempPath(), "artas-external-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(external);
        try
        {
            var file = Path.Combine(external, "note.txt");
            var direct = await _dispatcher.ExecuteAsync(Request("create_file", Args("path", file, "content", "hello")), CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, direct.Status);
            Assert.True(File.Exists(file));

            var systemTarget = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "artas-autonomous-test.txt")
                : "/etc/artas-autonomous-test.txt";
            var autonomous = await _dispatcher.ExecuteAsync(Request("create_file", Args("path", systemTarget, "content", "hello")) with { Origin = ToolExecutionOrigin.AutonomousPlan }, CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Blocked, autonomous.Status);
            Assert.False(File.Exists(systemTarget));
        }
        finally
        {
            Directory.Delete(external, recursive: true);
        }
    }

    [Fact]
    public async Task CreateFolderReadAndListWorkInsideTrustedRoot()
    {
        var created = await ExecuteAsync("create_folder", Args("path", "project/docs"));
        Assert.Equal(ToolExecutionStatus.Success, created.Status);

        var file = await ExecuteAsync("create_file", Args("path", "project/docs/notes.txt", "content", "hello"));
        Assert.Equal(ToolExecutionStatus.Success, file.Status);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_rootPath, "project/docs/notes.txt")));

        var read = await ExecuteAsync("read_text_file", Args("path", "project/docs/notes.txt"));
        Assert.Equal(ToolExecutionStatus.Success, read.Status);
        Assert.Equal("hello", read.UserFacingDetail);

        var list = await ExecuteAsync("list_directory", Args("path", "project/docs"));
        Assert.Equal(ToolExecutionStatus.Success, list.Status);
        Assert.Contains("notes.txt", list.UserFacingDetail);
    }

    [Fact]
    public async Task ApprovalDoesNotPermitChangedFileContent()
    {
        var request = Request("create_file", Args("path", "site/app.js", "content", "console.log('safe')")) with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        var changed = Request("create_file", Args("path", "site/app.js", "content", "console.log('changed')")) with
        {
            Approval = new ToolApproval("create_file", first.ApprovalFingerprint!),
            Origin = ToolExecutionOrigin.AutonomousPlan,
        };
        var second = await _dispatcher.ExecuteAsync(changed, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, second.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "site/app.js")));
    }

    [Fact]
    public async Task OfficeDocumentExtensionsCreateRealOpenXmlPackages()
    {
        foreach (var (name, requiredEntry) in new[]
        {
            ("report.docx", "word/document.xml"),
            ("table.xlsx", "xl/workbook.xml"),
           ("slides.pptx", "ppt/presentation.xml"),
        })
        {
            var result = await ExecuteAsync("create_file", Args("path", name, "content", "hello  мир"));

            Assert.Equal(ToolExecutionStatus.Success, result.Status);
            var fullPath = Path.Combine(_rootPath, name);
            Assert.True(File.Exists(fullPath));
            using var archive = ZipFile.OpenRead(fullPath);
            Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
            Assert.NotNull(archive.GetEntry(requiredEntry));
            var validator = new OpenXmlValidator();
            if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            {
                using var document = WordprocessingDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
                Assert.Contains("hello  мир", document.MainDocumentPart!.Document!.InnerText);
            }
            else if (name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                using var document = SpreadsheetDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
                Assert.Contains("hello  мир", document.WorkbookPart!.WorksheetParts.Single().Worksheet!.InnerText);
            }
            else
            {
                using var document = PresentationDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
                Assert.Contains("hello  мир", document.PresentationPart!.SlideParts.Single().Slide!.InnerText);
            }
        }
    }

    [Fact]
    public async Task OfficeDocumentsCanBeAppendedAndReadBack()
    {
        foreach (var name in new[] { "notes.docx", "table.xlsx", "slides.pptx" })
        {
            var created = await ExecuteAsync("create_file", Args("path", name, "content", "first"));
            Assert.Equal(ToolExecutionStatus.Success, created.Status);

            var appended = await ConfirmThenExecute("append_file", Args("path", name, "content", "  second  "));
            Assert.Equal(ToolExecutionStatus.Success, appended.Status);

            var read = await ExecuteAsync("read_text_file", Args("path", name));
            Assert.Equal(ToolExecutionStatus.Success, read.Status);
            Assert.Contains("first", read.UserFacingDetail);
            Assert.Contains("  second  ", read.UserFacingDetail);
            var fullPath = Path.Combine(_rootPath, name);
            var validator = new OpenXmlValidator();
            if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            {
                using var document = WordprocessingDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
            }
            else if (name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                using var document = SpreadsheetDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
            }
            else
            {
                using var document = PresentationDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
                var slideTexts = document.PresentationPart!.Presentation!.SlideIdList!.Elements<DocumentFormat.OpenXml.Presentation.SlideId>()
                    .Select(id => ((DocumentFormat.OpenXml.Packaging.SlidePart)document.PresentationPart.GetPartById(id.RelationshipId!)).Slide!.InnerText)
                    .ToArray();
                Assert.Equal(2, slideTexts.Length);
                Assert.Contains("first", slideTexts[0]);
                Assert.DoesNotContain("second", slideTexts[0]);
                Assert.Contains("  second  ", slideTexts[1]);
            }
        }

        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(_rootPath, ".artas/backups")));
    }

    [Fact]
    public async Task AppendMissingOfficeDocumentCreatesRealPackage()
    {
        var result = await ExecuteAsync("append_file", Args("path", "created.docx", "content", "hello"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        using var archive = ZipFile.OpenRead(Path.Combine(_rootPath, "created.docx"));
        Assert.NotNull(archive.GetEntry("word/document.xml"));
    }

    [Fact]
    public async Task OfficeDocumentsSupportExactReplacement()
    {
        foreach (var name in new[] { "replace.docx", "replace.xlsx", "replace.pptx" })
        {
            var created = await ExecuteAsync("create_file", Args("path", name, "content", "alpha beta alpha"));
            Assert.Equal(ToolExecutionStatus.Success, created.Status);

            var replaced = await ConfirmThenExecute("replace_in_file", Args("path", name, "old_text", "alpha", "new_text", "gamma", "replace_all", true));

            Assert.Equal(ToolExecutionStatus.Success, replaced.Status);
            var read = await ExecuteAsync("read_text_file", Args("path", name));
            Assert.DoesNotContain("alpha", read.UserFacingDetail);
            Assert.Contains("gamma beta gamma", read.UserFacingDetail);
            var fullPath = Path.Combine(_rootPath, name);
            var validator = new OpenXmlValidator();
            if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
            {
                using var document = WordprocessingDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
            }
            else if (name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                using var document = SpreadsheetDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
            }
            else
            {
                using var document = PresentationDocument.Open(fullPath, false);
                Assert.Empty(validator.Validate(document));
            }
        }
    }

    [Fact]
    public async Task DocxReplacementWorksAcrossSplitRuns()
    {
        var created = await ExecuteAsync("create_file", Args("path", "split.docx", "content", "alpha beta"));
        Assert.Equal(ToolExecutionStatus.Success, created.Status);
        var fullPath = Path.Combine(_rootPath, "split.docx");
        using (var document = WordprocessingDocument.Open(fullPath, true))
        {
            var text = document.MainDocumentPart!.Document!.Body!.Descendants<DocumentFormat.OpenXml.Wordprocessing.Text>().Single();
            text.Text = "alp";
            text.Parent!.Parent!.Append(new DocumentFormat.OpenXml.Wordprocessing.Run(new DocumentFormat.OpenXml.Wordprocessing.Text("ha beta")));
            document.MainDocumentPart.Document.Save();
        }

        var replaced = await ConfirmThenExecute("replace_in_file", Args("path", "split.docx", "old_text", "alpha", "new_text", "gamma"));

        Assert.Equal(ToolExecutionStatus.Success, replaced.Status);
        var read = await ExecuteAsync("read_text_file", Args("path", "split.docx"));
        Assert.Equal("gamma beta", read.UserFacingDetail);
    }

    [Fact]
    public async Task PdfExtensionCreatesRealReadablePdf()
    {
        var result = await ExecuteAsync("create_file", Args("path", "report.pdf", "content", "hello PDF\nПривет"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var output = Path.Combine(_rootPath, "report.pdf");
        Assert.True(new FileInfo(output).Length > 500);
        using var document = PdfDocument.Open(output);
        var extracted = string.Join('\n', document.GetPages().Select(page => page.Text));
        Assert.Contains("hello PDF", extracted);
        Assert.Contains("Привет", extracted);
    }

    [Fact]
    public async Task ReadTextFileExtractsSimpleRtfText()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "note.rtf"), "{\\rtf1\\ansi hello \\u1055\\u1088\\u1080\\u1074\\u1077\\u1090}");

        var result = await ExecuteAsync("read_text_file", Args("path", "note.rtf"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("hello", result.UserFacingDetail);
        Assert.Contains("Привет", result.UserFacingDetail);
    }

    [Fact]
    public async Task ReadTextFileExtractsGeneratedPdfText()
    {
        var created = await ExecuteAsync("create_file", Args("path", "readable.pdf", "content", "hello readable PDF\nПривет чтение"));
        Assert.Equal(ToolExecutionStatus.Success, created.Status);

        var result = await ExecuteAsync("read_text_file", Args("path", "readable.pdf"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("hello readable PDF", result.UserFacingDetail);
        Assert.Contains("Привет чтение", result.UserFacingDetail);
    }

    [Fact]
    public async Task PdfCreationRejectsControlTextWithoutLeavingOutput()
    {
        var result = await ExecuteAsync("create_file", Args("path", "bad.pdf", "content", "hello\u0001"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "bad.pdf")));
    }

    [Fact]
    public async Task AutonomousActiveFileRequiresExactApprovalBeforeCreation()
    {
        var request = Request("create_file", Args("path", "site/app.js", "content", "console.log('x')")) with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.NotNull(first.ApprovalFingerprint);
        Assert.False(File.Exists(Path.Combine(_rootPath, "site/app.js")));

        var wrong = request with { Approval = new ToolApproval("create_file", "wrong") };
        var wrongResult = await _dispatcher.ExecuteAsync(wrong, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, wrongResult.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "site/app.js")));

        var approved = request with { Approval = new ToolApproval("create_file", first.ApprovalFingerprint!) };
        var second = await _dispatcher.ExecuteAsync(approved, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, second.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "site/app.js")));
    }

    [Fact]
    public async Task AppendExistingFileUsesConfirmationBackupAndOptimisticConcurrency()
    {
        var path = Path.Combine(_rootPath, "notes.txt");
        await File.WriteAllTextAsync(path, "one");

        var approved = await ConfirmThenExecute("append_file", Args("path", "notes.txt", "content", "two"));

        Assert.Equal(ToolExecutionStatus.Success, approved.Status);
        Assert.Equal("one\ntwo", await File.ReadAllTextAsync(path));
        Assert.True(Directory.EnumerateFiles(Path.Combine(_rootPath, ".artas", "backups")).Any());
    }

    [Fact]
    public async Task ReplaceDoesNotOverwriteExternalChangeAfterConfirmation()
    {
        var path = Path.Combine(_rootPath, "replace.txt");
        await File.WriteAllTextAsync(path, "alpha beta");
        var request = Request("replace_in_file", Args("path", "replace.txt", "old_text", "beta", "new_text", "omega")) with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);

        await File.WriteAllTextAsync(path, "alpha external");
        var approved = request with { Approval = new ToolApproval("replace_in_file", first.ApprovalFingerprint!) };
        var second = await _dispatcher.ExecuteAsync(approved, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Blocked, second.Status);
        Assert.Equal("alpha external", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ReplaceAllWorksAfterExactApproval()
    {
        var path = Path.Combine(_rootPath, "replace.txt");
        await File.WriteAllTextAsync(path, "beta alpha beta");

        var result = await ConfirmThenExecute("replace_in_file", Args("path", "replace.txt", "old_text", "beta", "new_text", "omega", "replace_all", true));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("omega alpha omega", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task DirectCopyAndMoveCanUseSafeAbsolutePathsOutsideHomeAndProject()
    {
        var sourceRoot = Path.Combine(Path.GetTempPath(), "artas-transfer-source-" + Guid.NewGuid().ToString("N"));
        var destinationRoot = Path.Combine(Path.GetTempPath(), "artas-transfer-destination-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(destinationRoot);
        var source = Path.Combine(sourceRoot, "file.txt");
        var copied = Path.Combine(destinationRoot, "copied.txt");
        var moved = Path.Combine(destinationRoot, "moved.txt");
        await File.WriteAllTextAsync(source, "payload");
        try
        {
            var copy = await _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("copy_path", Args("source", source, "destination", copied), .95), null, null) { Origin = ToolExecutionOrigin.DirectUser }, CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, copy.Status);
            Assert.True(File.Exists(copied));

            var move = await _dispatcher.ExecuteAsync(new ToolExecutionRequest(new FastIntent("move_path", Args("source", source, "destination", moved), .95), null, null) { Origin = ToolExecutionOrigin.DirectUser }, CancellationToken.None);
            Assert.Equal(ToolExecutionStatus.Success, move.Status);
            Assert.False(File.Exists(source));
            Assert.True(File.Exists(moved));
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(destinationRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DirectCopyAndMoveExecuteWithoutConfirmation()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "a.txt"), "data");
        var copied = await ExecuteAsync("copy_path", Args("source", "a.txt", "destination", "copy.txt"));
        Assert.Equal(ToolExecutionStatus.Success, copied.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "copy.txt")));

        var moved = await ExecuteAsync("move_path", Args("source", "copy.txt", "destination", "moved.txt"));
        Assert.Equal(ToolExecutionStatus.Success, moved.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "moved.txt")));
        Assert.False(File.Exists(Path.Combine(_rootPath, "copy.txt")));
    }

    [Fact]
    public async Task CopyMoveAndDeleteUseExactConfirmation()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "a.txt"), "data");
        Directory.CreateDirectory(Path.Combine(_rootPath, "backup"));

        var copy = await ConfirmThenExecute("copy_path", Args("source", "a.txt", "destination", "backup"));
        Assert.Equal(ToolExecutionStatus.Success, copy.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "backup/a.txt")));

        var move = await ConfirmThenExecute("move_path", Args("source", "backup/a.txt", "destination", "moved.txt"));
        Assert.Equal(ToolExecutionStatus.Success, move.Status);
        Assert.True(File.Exists(Path.Combine(_rootPath, "moved.txt")));

        var delete = await ConfirmThenExecute("delete_path", Args("path", "moved.txt"));
        Assert.Equal(ToolExecutionStatus.Success, delete.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "moved.txt")));
    }

    [Fact]
    public async Task DirectoryChangeAfterConfirmationInvalidatesDeleteApproval()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "tree"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "tree/one.txt"), "one");
        var request = Request("delete_path", Args("path", "tree"));
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.NotNull(first.ConfirmationFacts);
        Assert.Equal(1, first.ConfirmationFacts!.ItemCount);
        Assert.True(first.ConfirmationFacts.Irreversible);
        Assert.Equal(Path.Combine(_rootPath, "tree"), first.ConfirmationFacts.Target);

        await File.WriteAllTextAsync(Path.Combine(_rootPath, "tree/two.txt"), "two");
        var approved = request with { Approval = new ToolApproval("delete_path", first.ApprovalFingerprint!) };
        var second = await _dispatcher.ExecuteAsync(approved, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, second.Status);
        Assert.True(Directory.Exists(Path.Combine(_rootPath, "tree")));
    }

    [Fact]
    public async Task CopyIntoChildOfTrailingSlashSourceIsBlocked()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "tree"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "tree/file.txt"), "data");

        var result = await ExecuteAsync("copy_path", Args("source", "tree/", "destination", "tree/copy"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "tree/copy")));
    }

    [Fact]
    public async Task AppendRejectsUtf16InsteadOfConvertingItToUtf8()
    {
        var path = Path.Combine(_rootPath, "utf16.txt");
        await File.WriteAllTextAsync(path, "one", Encoding.Unicode);
        var before = await File.ReadAllBytesAsync(path);

        var result = await ExecuteAsync("append_file", Args("path", "utf16.txt", "content", "two"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task ReadPreviewReturnsPrefixOfLargerUtf8File()
    {
        var line = new string('x', 100) + "\n";
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "large.log"), string.Concat(Enumerable.Repeat(line, 1000)));

        var result = await ExecuteAsync("read_text_file", Args("path", "large.log", "max_chars", 20000));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal(20000, result.UserFacingDetail!.Length);
    }

    [Fact]
    public async Task InvalidUtf8PreviewBecomesStructuredFailure()
    {
        await File.WriteAllBytesAsync(Path.Combine(_rootPath, "broken.txt"), [0x61, 0xC3, 0x28, 0x62]);

        var result = await ExecuteAsync("read_text_file", Args("path", "broken.txt"));

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
    }

    [Fact]
    public async Task RecursiveDeleteRejectsNestedSymlink()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "tree/nested"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "tree/nested/file.txt"), "data");
        Directory.CreateSymbolicLink(Path.Combine(_rootPath, "tree/link"), _rootPath);

        var result = await ExecuteAsync("delete_path", Args("path", "tree"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.True(Directory.Exists(Path.Combine(_rootPath, "tree")));
    }

    [Fact]
    public async Task FilesystemFailureBecomesStructuredResultInsteadOfEscaping()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "blocker"), "file");

        var result = await ExecuteAsync("create_folder", Args("path", "blocker/child"));

        Assert.Equal(ToolExecutionStatus.Failed, result.Status);
    }

    [Fact]
    public async Task ExplicitDirectoryDestinationCopiesIntoExistingFolder()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "archive"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "a.txt"), "one");

        var result = await ConfirmThenExecute("copy_path", Args("source", "a.txt", "destination", "archive", "destination_is_directory", true));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(_rootPath, "archive/a.txt")));
    }

    [Fact]
    public async Task ExplicitDirectoryDestinationFailsClosedWhenFolderIsMissing()
    {
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "a.txt"), "one");

        var result = await ExecuteAsync("copy_path", Args("source", "a.txt", "destination", "missing-folder", "destination_is_directory", true));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "missing-folder")));
    }

    [Fact]
    public async Task CopyToTrailingSlashDestinationCreatesBesideTarget()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "source"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "source/notes.txt"), "one");

        var result = await ConfirmThenExecute("copy_path", Args("source", "source", "destination", "copied/"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(_rootPath, "copied/notes.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_rootPath, ".copied.artas-copy-*"));
    }

    [Fact]
    public async Task CancelledCopyLeavesNoDestinationOrStaging()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "source"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "source/notes.txt"), "one");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var request = Request("copy_path", Args("source", "source", "destination", "target")) with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var confirmation = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, confirmation.Status);

        var result = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("copy_path", confirmation.ApprovalFingerprint!) }, cancellation.Token);

        Assert.Equal(ToolExecutionStatus.Cancelled, result.Status);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "target")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_rootPath, ".source.artas-copy-*"));
    }

    [Fact]
    public async Task BackupSymlinkEscapeIsBlocked()
    {
        var outside = Path.Combine(Path.GetTempPath(), "artas-backup-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        try
        {
            Directory.CreateDirectory(Path.Combine(_rootPath, ".artas"));
            Directory.CreateSymbolicLink(Path.Combine(_rootPath, ".artas/backups"), outside);
            await File.WriteAllTextAsync(Path.Combine(_rootPath, "notes.txt"), "one");

            var result = await ConfirmThenExecute("append_file", Args("path", "notes.txt", "content", "two"));

            Assert.Equal(ToolExecutionStatus.Failed, result.Status);
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }


    [Fact]
    public async Task CreateArchivePackagesDirectoryWithoutOverwrite()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "docs/nested"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "docs/readme.txt"), "hello");
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "docs/nested/data.txt"), "data");

        var result = await ConfirmThenExecute("create_archive", Args("source", "docs", "destination", "backup/docs-copy"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        var archivePath = Path.Combine(_rootPath, "backup/docs-copy.zip");
        Assert.True(File.Exists(archivePath));
        using var archive = ZipFile.OpenRead(archivePath);
        Assert.NotNull(archive.GetEntry("docs/"));
        Assert.NotNull(archive.GetEntry("docs/readme.txt"));
        Assert.NotNull(archive.GetEntry("docs/nested/data.txt"));
        Assert.Null(archive.GetEntry("docs/missing.txt"));
    }

    [Fact]
    public async Task CreateArchiveRejectsTargetInsideSource()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "docs"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "docs/readme.txt"), "hello");

        var result = await ExecuteAsync("create_archive", Args("source", "docs", "destination", "docs/backup.zip"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
    }

    [Fact]
    public async Task CreateArchiveApprovalDoesNotPermitChangedSourceTree()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "docs"));
        var file = Path.Combine(_rootPath, "docs/readme.txt");
        await File.WriteAllTextAsync(file, "before");
        var request = Request("create_archive", Args("source", "docs", "destination", "docs.zip")) with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        await File.WriteAllTextAsync(file, "after-change");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));

        var second = await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval("create_archive", first.ApprovalFingerprint!) }, CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, second.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "docs.zip")));
    }


    [Fact]
    public async Task CreateArchiveRejectsSpecialFilesAndLinks()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(_rootPath, "docs"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "docs/readme.txt"), "hello");
        using (var mkfifo = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/mkfifo") { ArgumentList = { Path.Combine(_rootPath, "docs/pipe") } })!)
        {
            mkfifo.WaitForExit(2000);
            Assert.Equal(0, mkfifo.ExitCode);
        }

        var fifoResult = await ExecuteAsync("create_archive", Args("source", "docs", "destination", "fifo.zip"));
        Assert.True(fifoResult.Status is ToolExecutionStatus.Failed or ToolExecutionStatus.Blocked);

        File.Delete(Path.Combine(_rootPath, "docs/pipe"));
        File.CreateSymbolicLink(Path.Combine(_rootPath, "docs/link"), Path.Combine(_rootPath, "docs/readme.txt"));
        var linkResult = await ExecuteAsync("create_archive", Args("source", "docs", "destination", "link.zip"));

        Assert.True(linkResult.Status is ToolExecutionStatus.Failed or ToolExecutionStatus.Blocked);
    }


    [Fact]
    public async Task ExtractArchiveRoundTripsSafeZipAtomically()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "docs/nested/empty"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "docs/readme.txt"), "hello");
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "docs/nested/data.txt"), "data");
        Assert.Equal(ToolExecutionStatus.Success, (await ConfirmThenExecute("create_archive", Args("source", "docs", "destination", "docs-backup.zip"))).Status);

        var result = await ConfirmThenExecute("extract_archive", Args("path", "docs-backup.zip", "destination", "restored"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_rootPath, "restored/docs/readme.txt")));
        Assert.Equal("data", await File.ReadAllTextAsync(Path.Combine(_rootPath, "restored/docs/nested/data.txt")));
        Assert.True(Directory.Exists(Path.Combine(_rootPath, "restored/docs/nested/empty")));
        Assert.Empty(Directory.GetFileSystemEntries(_rootPath, ".artas-extract-*"));
    }


    [Fact]
    public async Task ExtractArchiveHandlesImplicitParentsAndUnicodeNames()
    {
        CreateZip("nested.zip", ("a/b/", string.Empty, 0), ("a/b/привет.txt", "unicode", 0));

        var result = await ConfirmThenExecute("extract_archive", Args("path", "nested.zip", "destination", "unicode-out"));

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Equal("unicode", await File.ReadAllTextAsync(Path.Combine(_rootPath, "unicode-out/a/b/привет.txt")));
    }

    [Fact]
    public async Task ExtractArchiveRejectsTraversalAndNonemptyTarget()
    {
        CreateZip("evil.zip", ("../evil.txt", "bad", 0));
        var traversal = await ExecuteAsync("extract_archive", Args("path", "evil.zip", "destination", "out"));
        Assert.Equal(ToolExecutionStatus.Blocked, traversal.Status);
        Assert.False(File.Exists(Path.Combine(_rootPath, "evil.txt")));

        CreateZip("safe.zip", ("safe.txt", "good", 0));
        Directory.CreateDirectory(Path.Combine(_rootPath, "occupied"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "occupied/existing.txt"), "keep");
        var occupied = await ExecuteAsync("extract_archive", Args("path", "safe.zip", "destination", "occupied"));

        Assert.Equal(ToolExecutionStatus.Blocked, occupied.Status);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(_rootPath, "occupied/existing.txt")));
    }

    [Fact]
    public async Task ExtractArchiveRejectsExecutableSymlinkAndCaseConflicts()
    {
        CreateZip("payload.zip", ("safe.txt", "MZ payload", 0));
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("extract_archive", Args("path", "payload.zip", "destination", "payload-out"))).Status);

        CreateZip("link.zip", ("link", "target", 0xa000 << 16));
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("extract_archive", Args("path", "link.zip", "destination", "link-out"))).Status);

        CreateZip("case.zip", ("Foo.txt", "one", 0), ("foo.txt", "two", 0));
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("extract_archive", Args("path", "case.zip", "destination", "case-out"))).Status);

        CreateZip("reserved.zip", (".artas/undo/state.json", "bad", 0));
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("extract_archive", Args("path", "reserved.zip", "destination", "reserved-out"))).Status);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "reserved-out")));
    }

    [Fact]
    public async Task ReservedArtasStateIsBlockedFromGenericFileTools()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, ".artas", "undo"));
        var internalFile = Path.Combine(_rootPath, ".artas", "undo", "state.json");
        await File.WriteAllTextAsync(internalFile, "{}");

        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("create_file", Args("path", ".artas/injected.txt", "content", "bad"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("create_folder", Args("path", ".artas/newdir"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("append_file", Args("path", ".artas/undo/state.json", "content", "bad"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("replace_in_file", Args("path", ".artas/undo/state.json", "old_text", "{}", "new_text", "bad"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("read_text_file", Args("path", ".artas/undo/state.json"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("copy_path", Args("source", ".artas/undo/state.json", "destination", "copy.json"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("move_path", Args("source", ".artas/undo/state.json", "destination", "moved.json"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("delete_path", Args("path", ".artas/undo/state.json"))).Status);

        Assert.Equal("{}", await File.ReadAllTextAsync(internalFile));
        Assert.False(File.Exists(Path.Combine(_rootPath, ".artas/injected.txt")));
        Assert.False(File.Exists(Path.Combine(_rootPath, "copy.json")));
        Assert.False(File.Exists(Path.Combine(_rootPath, "moved.json")));
    }

    [Fact]
    public async Task DirectoriesContainingReservedRecoveryStateCannotBeMutatedAsAWhole()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "project/nested/.artas"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "project/nested/.artas/state.json"), "{}");

        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("copy_path", Args("source", "project", "destination", "project-copy"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("move_path", Args("source", "project", "destination", "project-moved"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("delete_path", Args("path", "project"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("create_archive", Args("source", "project", "destination", "project.zip"))).Status);

        Assert.True(Directory.Exists(Path.Combine(_rootPath, "project")));
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "project-copy")));
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "project-moved")));
        Assert.False(File.Exists(Path.Combine(_rootPath, "project.zip")));
    }

    [Fact]
    public async Task DirectoriesContainingDuplicateQuarantineCannotBeMutatedAsAWhole()
    {
        Directory.CreateDirectory(Path.Combine(_rootPath, "project/.artas_duplicate_quarantine"));
        await File.WriteAllTextAsync(Path.Combine(_rootPath, "project/.artas_duplicate_quarantine/copy.txt"), "copy");

        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("move_path", Args("source", "project", "destination", "project-moved"))).Status);
        Assert.Equal(ToolExecutionStatus.Blocked, (await ExecuteAsync("delete_path", Args("path", "project"))).Status);
        Assert.True(Directory.Exists(Path.Combine(_rootPath, "project/.artas_duplicate_quarantine")));
    }

    [Fact]
    public void TrustedRootMayItselfLiveBelowAnUnrelatedArtasAncestor()
    {
        var nested = Path.Combine(_rootPath, ".artas", "project");
        Directory.CreateDirectory(nested);
        var nestedRoot = TrustedRoot.Create(nested);

        var resolved = SafePathResolver.ResolveWithin(nestedRoot, "normal.txt");

        Assert.Equal(Path.Combine(nested, "normal.txt"), resolved);
    }

    [Fact]
    public async Task PathEscapeIsBlocked()
    {
        var result = await ExecuteAsync("create_file", Args("path", "../outside.txt", "content", "bad"));

        Assert.Equal(ToolExecutionStatus.Blocked, result.Status);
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


    private void CreateZip(string name, params (string Entry, string Content, int Attributes)[] entries)
    {
        var path = Path.Combine(_rootPath, name);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var item in entries)
        {
            var entry = archive.CreateEntry(item.Entry);
            entry.ExternalAttributes = item.Attributes;
            using var writer = new StreamWriter(entry.Open());
            writer.Write(item.Content);
        }
    }

    private async Task<ToolExecutionResult> ConfirmThenExecute(string tool, IReadOnlyDictionary<string, object?> arguments)
    {
        var request = Request(tool, arguments) with { Origin = ToolExecutionOrigin.AutonomousPlan };
        var first = await _dispatcher.ExecuteAsync(request, CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.RequiresConfirmation, first.Status);
        Assert.NotNull(first.ApprovalFingerprint);
        return await _dispatcher.ExecuteAsync(request with { Approval = new ToolApproval(tool, first.ApprovalFingerprint!) }, CancellationToken.None);
    }

    private Task<ToolExecutionResult> ExecuteAsync(string tool, IReadOnlyDictionary<string, object?> arguments) =>
        _dispatcher.ExecuteAsync(Request(tool, arguments), CancellationToken.None);

    private ToolExecutionRequest Request(string tool, IReadOnlyDictionary<string, object?> arguments) =>
        new(new FastIntent(tool, arguments, .95), _root, null);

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
