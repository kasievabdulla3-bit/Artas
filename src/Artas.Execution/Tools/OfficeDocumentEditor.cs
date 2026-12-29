using System.IO.Compression;
using System.Text;
using Artas.Core.Errors;
using Artas.Core.Paths;
using Artas.Infrastructure.Files;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Artas.Execution.Tools;

internal static class OfficeDocumentEditor
{
    public static bool IsOfficeDocument(string extension) => OfficeDocumentWriter.CanWrite(extension);

    public static string ReadText(string path, string extension, int maxChars, CancellationToken cancellationToken)
    {
        EnsureBoundedPackage(path);
        var text = extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
            ? ReadDocx(path)
            : extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
                ? ReadXlsx(path, maxChars + 1)
                : ReadPptx(path);
        cancellationToken.ThrowIfCancellationRequested();
        return text.Length <= maxChars ? text : text[..maxChars] + "\n… document output truncated";
    }

    public static void ValidateAppendable(string path, string extension)
    {
        EnsureBoundedPackage(path);
        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            using var document = WordprocessingDocument.Open(path, false);
            if (document.MainDocumentPart?.Document?.Body is null)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "DOCX document has no editable body.", path);
            }

            return;
        }

        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            using var document = SpreadsheetDocument.Open(path, false);
            if (OrderedWorksheetParts(document).FirstOrDefault()?.Worksheet?.GetFirstChild<SheetData>() is null)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "XLSX workbook has no editable worksheet data.", path);
            }

            return;
        }

        using var presentation = PresentationDocument.Open(path, false);
        if (OrderedSlideParts(presentation).FirstOrDefault()?.Slide?.Descendants<P.TextBody>().FirstOrDefault() is null)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "PPTX presentation has no editable slide text container.", path);
        }
    }

    public static void AppendTextAtomically(TrustedRoot root, string relativePath, string extension, string content, CancellationToken cancellationToken)
    {
        EditAtomically(root, relativePath, tempPath =>
        {
            if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            {
                AppendDocx(tempPath, content);
            }
            else if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                AppendXlsx(tempPath, content);
            }
            else
            {
                AppendPptx(tempPath, content);
            }
        }, cancellationToken);
    }

    public static int CountReplaceableOccurrences(string path, string extension, string oldText)
    {
        EnsureBoundedPackage(path);
        if (oldText.Length == 0)
        {
            return 0;
        }

        if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            using var document = WordprocessingDocument.Open(path, false);
            var body = document.MainDocumentPart?.Document?.Body;
            return body?.Descendants<Paragraph>().Sum(paragraph => HasStructuralSeparators(paragraph) ? 0 : CountOccurrences(string.Concat(paragraph.Descendants<DocumentFormat.OpenXml.Wordprocessing.Text>().Select(text => text.Text)), oldText)) ?? 0;
        }

        if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            using var document = SpreadsheetDocument.Open(path, false);
            var sharedStrings = document.WorkbookPart?.SharedStringTablePart?.SharedStringTable;
            return OrderedWorksheetParts(document).SelectMany(part => part.Worksheet?.Descendants<Cell>() ?? Enumerable.Empty<Cell>()).Sum(cell => TryGetReplaceableCellText(cell, sharedStrings, out var text) && CountOccurrences(text, oldText) is var count ? count : 0);
        }

        using var presentation = PresentationDocument.Open(path, false);
        return OrderedSlideParts(presentation).SelectMany(part => part.Slide?.Descendants<A.Paragraph>() ?? Enumerable.Empty<A.Paragraph>()).Sum(paragraph => HasStructuralSeparators(paragraph) ? 0 : CountOccurrences(string.Concat(paragraph.Descendants<A.Text>().Select(text => text.Text)), oldText));
    }

    public static int ReplaceTextAtomically(TrustedRoot root, string relativePath, string extension, string oldText, string newText, bool replaceAll, CancellationToken cancellationToken)
    {
        var replaced = 0;
        EditAtomically(root, relativePath, tempPath =>
        {
            if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            {
                replaced = ReplaceDocx(tempPath, oldText, newText, replaceAll);
            }
            else if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                replaced = ReplaceXlsx(tempPath, oldText, newText, replaceAll);
            }
            else
            {
                replaced = ReplacePptx(tempPath, oldText, newText, replaceAll);
            }
        }, cancellationToken);
        return replaced;
    }

    private static string ReadDocx(string path)
    {
        using var document = WordprocessingDocument.Open(path, false);
        var body = document.MainDocumentPart?.Document?.Body;
        return body is null
            ? string.Empty
            : string.Join('\n', body.Descendants<Paragraph>().Select(paragraph => paragraph.InnerText));
    }

    private static string ReadXlsx(string path, int maxChars)
    {
        using var document = SpreadsheetDocument.Open(path, false);
        var sharedStrings = document.WorkbookPart?.SharedStringTablePart?.SharedStringTable;
        var output = new StringBuilder(Math.Min(maxChars, 8192));
        foreach (var worksheetPart in OrderedWorksheetParts(document))
        {
            var currentRow = 1L;
            foreach (var row in worksheetPart.Worksheet?.Descendants<Row>() ?? Enumerable.Empty<Row>())
            {
                if (output.Length >= maxChars)
                {
                    return output.ToString();
                }

                var rowIndex = row.RowIndex?.Value is { } index ? Math.Max((long)index, currentRow) : currentRow;
                while (currentRow < rowIndex && output.Length < maxChars)
                {
                    output.Append('\n');
                    currentRow++;
                }

                AppendRowText(output, row, sharedStrings, maxChars - output.Length);
                if (output.Length < maxChars)
                {
                    output.Append('\n');
                }

                currentRow = rowIndex + 1;
            }
        }

        return TrimFinalNewline(output);
    }

    private static string TrimFinalNewline(StringBuilder output) =>
        output.Length != 0 && output[^1] == '\n' ? output.ToString(0, output.Length - 1) : output.ToString();

    private static string ReadPptx(string path)
    {
        using var document = PresentationDocument.Open(path, false);
        var slides = new List<string>();
        foreach (var slidePart in OrderedSlideParts(document))
        {
            var paragraphs = slidePart.Slide?.Descendants<A.Paragraph>().Select(paragraph => paragraph.InnerText) ?? Enumerable.Empty<string>();
            slides.Add(string.Join('\n', paragraphs.Where(line => line.Length != 0)));
        }

        return string.Join("\n\n", slides.Where(slide => slide.Length != 0));
    }

    private static void AppendDocx(string path, string content)
    {
        using var document = WordprocessingDocument.Open(path, true);
        var body = document.MainDocumentPart?.Document?.Body ?? throw new ArtasException(ArtasErrorCode.InvalidInput, "DOCX document has no editable body.", path);
        var sectionProperties = body.Elements<SectionProperties>().LastOrDefault();
        foreach (var line in Lines(content))
        {
            var paragraph = new Paragraph(new DocumentFormat.OpenXml.Wordprocessing.Run(new DocumentFormat.OpenXml.Wordprocessing.Text(line) { Space = SpaceProcessingModeValues.Preserve }));
            if (sectionProperties is null)
            {
                body.Append(paragraph);
            }
            else
            {
                sectionProperties.InsertBeforeSelf(paragraph);
            }
        }

        document.MainDocumentPart.Document.Save();
    }

    private static void AppendXlsx(string path, string content)
    {
        using var document = SpreadsheetDocument.Open(path, true);
        var worksheetPart = OrderedWorksheetParts(document).FirstOrDefault() ?? throw new ArtasException(ArtasErrorCode.InvalidInput, "XLSX workbook has no editable worksheet.", path);
        var sheetData = worksheetPart.Worksheet?.GetFirstChild<SheetData>() ?? throw new ArtasException(ArtasErrorCode.InvalidInput, "XLSX worksheet has no sheet data.", path);
        var rowIndex = sheetData.Elements<Row>().Select(row => row.RowIndex?.Value ?? 0U).DefaultIfEmpty(0U).Max();
        foreach (var line in Lines(content))
        {
            rowIndex++;
            var row = new Row { RowIndex = rowIndex };
            var columns = line.Split('\t', StringSplitOptions.None);
            for (var columnIndex = 0; columnIndex < columns.Length; columnIndex++)
            {
                row.Append(new Cell(new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(columns[columnIndex])))
                {
                    CellReference = OfficeDocumentWriter.ColumnName(columnIndex) + rowIndex,
                    DataType = CellValues.InlineString,
                });
            }

            sheetData.Append(row);
        }

        worksheetPart.Worksheet!.Save();
    }

    private static void AppendPptx(string path, string content)
    {
        using var document = PresentationDocument.Open(path, true);
        if (!OrderedSlideParts(document).Any())
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "PPTX presentation has no editable slide.", path);
        }

        OfficeDocumentWriter.AppendPptxSections(document, OfficeDocumentWriter.PptxSections(content));
    }

    private static int ReplaceDocx(string path, string oldText, string newText, bool replaceAll)
    {
        using var document = WordprocessingDocument.Open(path, true);
        var body = document.MainDocumentPart?.Document?.Body ?? throw new ArtasException(ArtasErrorCode.InvalidInput, "DOCX document has no editable body.", path);
        var remaining = replaceAll ? int.MaxValue : 1;
        var replaced = 0;
        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            if (HasStructuralSeparators(paragraph))
            {
                continue;
            }

            if (remaining == 0)
            {
                break;
            }

            var elements = paragraph.Descendants<DocumentFormat.OpenXml.Wordprocessing.Text>().Cast<OpenXmlLeafTextElement>().ToArray();
            var count = ReplaceInElements(elements, oldText, newText, remaining);
            replaced += count;
            remaining -= count;
        }

        document.MainDocumentPart.Document!.Save();
        return replaced;
    }

    private static IEnumerable<WorksheetPart> OrderedWorksheetParts(SpreadsheetDocument document)
    {
        var workbookPart = document.WorkbookPart;
        if (workbookPart is null)
        {
            yield break;
        }

        foreach (var sheet in workbookPart.Workbook?.Sheets?.Elements<Sheet>() ?? Enumerable.Empty<Sheet>())
        {
            if (sheet.Id?.Value is { Length: > 0 } relationshipId && workbookPart.GetPartById(relationshipId) is WorksheetPart worksheetPart)
            {
                yield return worksheetPart;
            }
        }
    }

    private static IEnumerable<SlidePart> OrderedSlideParts(PresentationDocument document)
    {
        var presentationPart = document.PresentationPart;
        if (presentationPart is null)
        {
            yield break;
        }

        foreach (var slideId in presentationPart.Presentation?.SlideIdList?.Elements<SlideId>() ?? Enumerable.Empty<SlideId>())
        {
            if (slideId.RelationshipId?.Value is { Length: > 0 } relationshipId && presentationPart.GetPartById(relationshipId) is SlidePart slidePart)
            {
                yield return slidePart;
            }
        }
    }

    private static void AppendRowText(StringBuilder output, Row row, SharedStringTable? sharedStrings, int remainingChars)
    {
        var expectedColumn = 1;
        var firstValue = true;
        foreach (var cell in row.Elements<Cell>())
        {
            if (remainingChars <= 0)
            {
                return;
            }

            var columnIndex = CellColumnIndex(cell);
            if (columnIndex <= 0)
            {
                columnIndex = expectedColumn;
            }

            var separatorCount = firstValue ? columnIndex - 1 : columnIndex - expectedColumn + 1;
            separatorCount = Math.Min(separatorCount, remainingChars);
            for (var separator = 0; separator < separatorCount; separator++)
            {
                output.Append('\t');
                remainingChars--;
            }

            if (remainingChars <= 0)
            {
                return;
            }

            var text = CellText(cell, sharedStrings);
            output.Append(text[..Math.Min(text.Length, remainingChars)]);
            remainingChars -= Math.Min(text.Length, remainingChars);
            firstValue = false;
            expectedColumn = columnIndex + 1;
        }
    }

    private static int CellColumnIndex(Cell cell)
    {
        var reference = cell.CellReference?.Value;
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }

        var index = 0;
        foreach (var character in reference)
        {
            if (!char.IsAsciiLetterUpper(character))
            {
                break;
            }

            index = (index * 26) + character - 'A' + 1;
        }

        return index;
    }

    private static bool TryGetReplaceableCellText(Cell cell, SharedStringTable? sharedStrings, out string text)
    {
        text = string.Empty;
        if (cell.GetFirstChild<CellFormula>() is not null)
        {
            return false;
        }

        if (cell.DataType?.Value == CellValues.InlineString)
        {
            var inline = cell.InlineString;
            if (inline?.ChildElements.Count == 1 && inline.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.Text>() is not null)
            {
                text = inline.InnerText;
                return true;
            }

            return false;
        }

        if (cell.DataType?.Value == CellValues.SharedString
            && int.TryParse(cell.CellValue?.Text, out var index)
            && sharedStrings?.ElementAtOrDefault(index) is SharedStringItem item
            && item.ChildElements.Count == 1
            && item.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.Text>() is not null)
        {
            text = item.InnerText;
            return true;
        }

        return false;
    }

    private static int ReplaceXlsx(string path, string oldText, string newText, bool replaceAll)
    {
        using var document = SpreadsheetDocument.Open(path, true);
        var remaining = replaceAll ? int.MaxValue : 1;
        var replaced = 0;
        foreach (var worksheetPart in OrderedWorksheetParts(document))
        {
            foreach (var cell in worksheetPart.Worksheet?.Descendants<Cell>() ?? Enumerable.Empty<Cell>())
            {
                if (remaining == 0)
                {
                    break;
                }

                var sharedStrings = document.WorkbookPart?.SharedStringTablePart?.SharedStringTable;
                if (!TryGetReplaceableCellText(cell, sharedStrings, out var text) || !text.Contains(oldText, StringComparison.Ordinal))
                {
                    continue;
                }

                cell.DataType = CellValues.InlineString;
                cell.CellValue = null;
                cell.InlineString = new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(text));
                var count = ReplaceInElements(cell.InlineString.Descendants<DocumentFormat.OpenXml.Spreadsheet.Text>().Cast<OpenXmlLeafTextElement>().ToArray(), oldText, newText, remaining);
                replaced += count;
                remaining -= count;
            }

            worksheetPart.Worksheet?.Save();
        }

        return replaced;
    }

    private static int ReplacePptx(string path, string oldText, string newText, bool replaceAll)
    {
        using var document = PresentationDocument.Open(path, true);
        var remaining = replaceAll ? int.MaxValue : 1;
        var replaced = 0;
        foreach (var slidePart in OrderedSlideParts(document))
        {
            foreach (var paragraph in slidePart.Slide?.Descendants<A.Paragraph>() ?? Enumerable.Empty<A.Paragraph>())
            {
                if (HasStructuralSeparators(paragraph))
                {
                    continue;
                }

                if (remaining == 0)
                {
                    break;
                }

                var elements = paragraph.Descendants<A.Text>().Cast<OpenXmlLeafTextElement>().ToArray();
                var count = ReplaceInElements(elements, oldText, newText, remaining);
                replaced += count;
                remaining -= count;
            }

            slidePart.Slide?.Save();
        }

        return replaced;
    }

    private static bool HasStructuralSeparators(OpenXmlCompositeElement paragraph) =>
        paragraph.Descendants().Any(element => element.LocalName is "tab" or "br");

    private static int ReplaceInElements(OpenXmlLeafTextElement[] elements, string oldText, string newText, int maximum)
    {
        if (elements.Length == 0 || oldText.Length == 0 || maximum <= 0)
        {
            return 0;
        }

        var lengths = elements.Select(element => element.Text.Length).ToArray();
        var starts = new int[elements.Length];
        var total = 0;
        for (var index = 0; index < elements.Length; index++)
        {
            starts[index] = total;
            total += lengths[index];
        }

        var combined = string.Concat(elements.Select(element => element.Text));
        var occurrences = new List<int>();
        var position = 0;
        while (occurrences.Count < maximum && (position = combined.IndexOf(oldText, position, StringComparison.Ordinal)) >= 0)
        {
            occurrences.Add(position);
            position += oldText.Length;
        }

        for (var occurrenceIndex = occurrences.Count - 1; occurrenceIndex >= 0; occurrenceIndex--)
        {
            ReplaceOccurrence(elements, starts, lengths, occurrences[occurrenceIndex], oldText.Length, newText);
        }

        return occurrences.Count;
    }

    private static void ReplaceOccurrence(OpenXmlLeafTextElement[] elements, int[] starts, int[] lengths, int start, int oldLength, string newText)
    {
        var end = start + oldLength;
        var insertionPending = true;
        for (var index = 0; index < elements.Length; index++)
        {
            var nodeStart = starts[index];
            var nodeEnd = nodeStart + lengths[index];
            var overlapStart = Math.Max(start, nodeStart);
            var overlapEnd = Math.Min(end, nodeEnd);
            if (overlapStart >= overlapEnd)
            {
                continue;
            }

            var text = elements[index].Text;
            var relativeStart = overlapStart - nodeStart;
            var relativeEnd = overlapEnd - nodeStart;
            elements[index].Text = text[..relativeStart] + (insertionPending ? newText : string.Empty) + text[relativeEnd..];
            insertionPending = false;
        }
    }

    private static int CountOccurrences(string text, string oldText)
    {
        if (oldText.Length == 0)
        {
            return 0;
        }

        var count = 0;
        var position = 0;
        while ((position = text.IndexOf(oldText, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += oldText.Length;
        }

        return count;
    }

    private static void EditAtomically(TrustedRoot root, string relativePath, Action<string> edit, CancellationToken cancellationToken)
    {
        var fullPath = SafePathResolver.ResolveWithin(root, relativePath, mustExist: true);
        EnsureBoundedPackage(fullPath);
        var beforeInfo = new FileInfo(fullPath);
        var beforeLength = beforeInfo.Length;
        var beforeWriteTimeUtc = beforeInfo.LastWriteTimeUtc;
        var directory = Path.GetDirectoryName(fullPath)!;
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.office-tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Copy(fullPath, tempPath, overwrite: false);
            edit(tempPath);
            cancellationToken.ThrowIfCancellationRequested();
            var current = new FileInfo(fullPath);
            if (current.Length != beforeLength || current.LastWriteTimeUtc != beforeWriteTimeUtc)
            {
                throw new ArtasException(ArtasErrorCode.FileConflict, "Document changed while editing; staged changes were discarded.", fullPath);
            }

            CreateBackup(root, fullPath, cancellationToken);

            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static void CreateBackup(TrustedRoot root, string fullPath, CancellationToken cancellationToken)
    {
        TrustedBackupCatalog.CreateBackupAsync(root, Path.GetRelativePath(root.FullPath, fullPath), "document", cancellationToken).GetAwaiter().GetResult();
    }

    private static void EnsureBoundedPackage(string path)
    {
        const long maxCompressedBytes = 64L * 1024 * 1024;
        const long maxUncompressedBytes = 256L * 1024 * 1024;
        const int maxEntries = 2048;
        if (new FileInfo(path).Length > maxCompressedBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "Office document is too large for the bounded migration editor.", path);
        }

        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count > maxEntries || archive.Entries.Sum(entry => entry.Length) > maxUncompressedBytes)
            {
                throw new ArtasException(ArtasErrorCode.FileTooLarge, "Office document expands beyond the bounded migration editor limit.", path);
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "Office document is encrypted, corrupt, or not a valid Open XML package.", ex.Message, ex);
        }
    }

    private static string CellText(Cell cell, SharedStringTable? sharedStrings)
    {
        if (cell.DataType?.Value == CellValues.SharedString
            && int.TryParse(cell.CellValue?.Text, out var sharedIndex)
            && sharedStrings is not null
            && sharedIndex >= 0
            && sharedIndex < sharedStrings.Count())
        {
            return sharedStrings.Elements<SharedStringItem>().ElementAt(sharedIndex).InnerText;
        }

        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return cell.InlineString?.InnerText ?? string.Empty;
        }

        return cell.CellValue?.Text ?? cell.InnerText;
    }

    private static string[] Lines(string content) => content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
}
