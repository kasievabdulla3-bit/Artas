using System.IO.Compression;
using Artas.Core.Paths;
using Artas.Core.Routing;
using Artas.Core.Tools;
using Artas.Execution.Tools;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Xunit;

namespace Artas.Core.Tests.Tools;

public sealed class AnalyzeTableToolTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "artas-table-" + Guid.NewGuid().ToString("N"));
    private readonly TrustedRoot _root;

    public AnalyzeTableToolTests()
    {
        Directory.CreateDirectory(_rootPath);
        _root = TrustedRoot.Create(_rootPath);
    }

    [Fact]
    public async Task CsvStatisticsIncludeHeaderTypesDuplicatesAndRaggedRows()
    {
        var path = Path.Combine(_rootPath, "data.csv");
        await File.WriteAllTextAsync(path, "name,amount,when\nalpha,10,2024-01-01\nbeta,20,2024-01-03\nalpha,10,2024-01-01\nragged,5\n");

        var result = await new AnalyzeTableToolAction().ExecuteAsync(Request("data.csv"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Analyzed data rows: 4", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("header: yes", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("Exact duplicate rows", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("amount: numeric", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("when: date", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("Ragged rows", result.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task QuotedDelimiterAndMultilineCellAreParsedAsOneRow()
    {
        var path = Path.Combine(_rootPath, "data.csv");
        await File.WriteAllTextAsync(path, "text,value\n\"hello, world\",1\n\"line1\nline2\",2\n");

        var result = await new AnalyzeTableToolAction().ExecuteAsync(Request("data.csv"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("Analyzed data rows: 2", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("value: numeric", result.UserFacingDetail, StringComparison.Ordinal);
    }


    [Fact]
    public async Task QuoteInsideUnquotedFieldRemainsLiteral()
    {
        var path = Path.Combine(_rootPath, "data.csv");
        await File.WriteAllTextAsync(path, "text,value\nabc\"def,1\n");

        var result = await new AnalyzeTableToolAction().ExecuteAsync(Request("data.csv"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("abc\"def", result.UserFacingDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task XlsxUsesRealWorksheetCellsWithoutExecutingFormulas()
    {
        var path = Path.Combine(_rootPath, "book.xlsx");
        using (var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData(
                new Row(
                    InlineCell("A1", "name"),
                    InlineCell("B1", "amount"),
                    InlineCell("C1", "note")),
                new Row(
                    InlineCell("A2", "alpha"),
                    NumberCell("B2", 10),
                    new Cell { CellReference = "C2", CellFormula = new CellFormula("1+1"), CellValue = new CellValue("2") }),
                new Row(
                    InlineCell("A3", "alpha"),
                    NumberCell("B3", 10),
                    InlineCell("C3", "2")),
                new Row(
                    InlineCell("A4", "beta"),
                    NumberCell("B4", 20)),
                new Row(
                    new Cell { CellReference = "A5", CellFormula = new CellFormula("NOW()") })));
            var secondWorksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            secondWorksheetPart.Worksheet = new Worksheet(new SheetData(new Row(InlineCell("A1", "second-only"))));
            var sheets = workbookPart.Workbook.AppendChild(new Sheets());
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Data"
            });
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(secondWorksheetPart),
                SheetId = 2,
                Name = "Second"
            });
            workbookPart.Workbook.Save();
        }

        var result = await new AnalyzeTableToolAction().ExecuteAsync(Request("book.xlsx"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("source: xlsx sheet «Data»", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("Analyzed data rows: 4", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("amount: numeric", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("formula cells 2, without cached value 1", result.UserFacingDetail, StringComparison.Ordinal);

        var selected = await new AnalyzeTableToolAction().ExecuteAsync(Request("book.xlsx", "Second"), CancellationToken.None);
        Assert.Equal(ToolExecutionStatus.Success, selected.Status);
        Assert.Contains("source: xlsx sheet «Second»", selected.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("second-only", selected.UserFacingDetail, StringComparison.Ordinal);
    }


    [Fact]
    public async Task XlsxRecognizesBoundedDateStylesWithoutEvaluatingThem()
    {
        var path = Path.Combine(_rootPath, "dates.xlsx");
        using (var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
            stylesPart.Stylesheet = new Stylesheet(
                new NumberingFormats(new NumberingFormat { NumberFormatId = 165U, FormatCode = "yyyy-mm-dd" }),
                new CellFormats(new CellFormat { NumberFormatId = 165U, ApplyNumberFormat = true }));
            stylesPart.Stylesheet.Save();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var numericDate = NumberCell("A2", 45658);
            numericDate.StyleIndex = 0U;
            worksheetPart.Worksheet = new Worksheet(new SheetData(
                new Row(InlineCell("A1", "when")),
                new Row(numericDate)));
            var sheets = workbookPart.Workbook.AppendChild(new Sheets());
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Dates"
            });
            workbookPart.Workbook.Save();
        }

        var result = await new AnalyzeTableToolAction().ExecuteAsync(Request("dates.xlsx"), CancellationToken.None);

        Assert.Equal(ToolExecutionStatus.Success, result.Status);
        Assert.Contains("when: date", result.UserFacingDetail, StringComparison.Ordinal);
        Assert.Contains("XLSX date styles: 1", result.UserFacingDetail, StringComparison.Ordinal);
    }


    [Fact]
    public async Task XlsxWithDtdIsRejectedFailClosed()
    {
        var path = Path.Combine(_rootPath, "dtd.xlsx");
        using (var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData(new Row(InlineCell("A1", "safe"))));
            var sheets = workbookPart.Workbook.AppendChild(new Sheets());
            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Data"
            });
            workbookPart.Workbook.Save();
        }

        using (var archive = System.IO.Compression.ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("xl/worksheets/sheet1.xml")!;
            string xml;
            using (var reader = new StreamReader(entry.Open()))
            {
                xml = reader.ReadToEnd();
            }

            entry.Delete();
            var replaced = archive.CreateEntry("xl/worksheets/sheet1.xml");
            var declarationEnd = xml.StartsWith("<?xml", StringComparison.Ordinal) ? xml.IndexOf("?>", StringComparison.Ordinal) + 2 : 0;
            xml = xml.Insert(declarationEnd, "<!DOCTYPE worksheet [<!ENTITY artas-test \"expanded\">]>");
            using var writer = new StreamWriter(replaced.Open());
            writer.Write(xml);
        }

        var result = await new AnalyzeTableToolAction().ExecuteAsync(Request("dtd.xlsx"), CancellationToken.None);

        Assert.NotEqual(ToolExecutionStatus.Success, result.Status);
    }

    private static Cell InlineCell(string reference, string value) => new()
    {
        CellReference = reference,
        DataType = CellValues.InlineString,
        InlineString = new InlineString(new Text(value)),
    };

    private static Cell NumberCell(string reference, int value) => new()
    {
        CellReference = reference,
        DataType = CellValues.Number,
        CellValue = new CellValue(value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    };

    private ToolExecutionRequest Request(string path, string? sheet = null)
    {
        var arguments = new Dictionary<string, object?> { ["path"] = path };
        if (sheet is not null)
        {
            arguments["sheet"] = sheet;
        }

        return new ToolExecutionRequest(new FastIntent("analyze_table", arguments, .95), _root, null);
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
    }
}
