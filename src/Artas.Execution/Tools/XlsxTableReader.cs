using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Artas.Core.Errors;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Artas.Execution.Tools;

internal static partial class XlsxTableReader
{
    private const long MaxPackageBytes = 100L * 1024 * 1024;
    private const long MaxUncompressedBytes = 256L * 1024 * 1024;
    private const long MaxXmlMemberBytes = 8L * 1024 * 1024;
    private const int MaxEntries = 2048;
    private const int MaxSharedStrings = 100000;
    private const int MaxStyleRecords = 4096;
    private const int MaxCellEvents = 200000;
    private const int MaxRowEvents = 21000;
    private const int MaxColumns = 50;

    public static XlsxTableData Read(string path, string requestedSheet, CancellationToken cancellationToken)
    {
        EnsureBoundedPackage(path);
        try
        {
            using var document = SpreadsheetDocument.Open(path, false);
            var workbookPart = document.WorkbookPart ?? throw Invalid("XLSX workbook has no workbook part.", path);
            var workbook = workbookPart.Workbook ?? throw Invalid("XLSX workbook has no workbook document.", path);
            var sheetEntries = workbook.Sheets?.Elements<Sheet>().Select((sheet, index) => new XlsxSheetEntry(
                    index,
                    sheet.Id?.Value ?? string.Empty,
                    sheet.Name?.Value ?? $"Sheet{index + 1}",
                    sheet.State?.Value.ToString().ToUpperInvariant() is { Length: > 0 } state && state != "VISIBLE" ? state : "VISIBLE"))
                .ToList() ?? [];
            if (sheetEntries.Count == 0)
            {
                throw Invalid("XLSX workbook contains no sheets.", path);
            }

            var selected = ResolveSheet(sheetEntries, workbook, requestedSheet, path);
            if (selected.RelationshipId.Length == 0 || workbookPart.GetPartById(selected.RelationshipId) is not WorksheetPart worksheetPart)
            {
                throw Invalid("The selected XLSX sheet relationship cannot be resolved safely.", path);
            }

            var sharedStrings = ReadSharedStrings(workbookPart, path);
            var dateStyles = ReadDateStyles(workbookPart, path);
            var date1904 = workbook.Descendants<WorkbookProperties>().FirstOrDefault()?.Date1904?.Value == true;
            return ReadWorksheet(worksheetPart, sharedStrings, dateStyles, date1904, sheetEntries, selected, path, cancellationToken);
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or XmlException or InvalidDataException)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "XLSX workbook is encrypted, corrupt, or not a valid Open XML package.", ex.Message, ex);
        }
    }

    private static void EnsureBoundedPackage(string path)
    {
        if (new FileInfo(path).Length > MaxPackageBytes)
        {
            throw new ArtasException(ArtasErrorCode.FileTooLarge, "XLSX workbook is too large for bounded autonomous analysis.", path);
        }

        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count > MaxEntries)
            {
                throw new ArtasException(ArtasErrorCode.FileTooLarge, "XLSX workbook expands beyond bounded analysis limits.", path);
            }

            var uncompressedTotal = 0L;
            foreach (var entry in archive.Entries)
            {
                if (entry.Length > MaxUncompressedBytes - uncompressedTotal)
                {
                    throw new ArtasException(ArtasErrorCode.FileTooLarge, "XLSX workbook expands beyond bounded analysis limits.", path);
                }

                uncompressedTotal += entry.Length;
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            var totalXmlBytes = 0L;
            const long maxTotalXmlBytes = 64L * 1024 * 1024;
            var buffer = new byte[64 * 1024];
            foreach (var entry in archive.Entries)
            {
                if (!names.Add(entry.FullName))
                {
                    throw new ArtasException(ArtasErrorCode.InvalidInput, "XLSX contains duplicate package members, so its structure is ambiguous.", path);
                }

                if (!entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Length > MaxXmlMemberBytes)
                {
                    throw new ArtasException(ArtasErrorCode.FileTooLarge, "XLSX contains an XML part too large for bounded analysis.", path);
                }

                var memberBytes = 0L;
                using var stream = entry.Open();
                while (true)
                {
                    var read = stream.Read(buffer, 0, buffer.Length);
                    if (read == 0)
                    {
                        break;
                    }

                    memberBytes += read;
                    totalXmlBytes += read;
                    if (memberBytes > MaxXmlMemberBytes || totalXmlBytes > maxTotalXmlBytes)
                    {
                        throw new ArtasException(ArtasErrorCode.FileTooLarge, "XLSX XML expands beyond bounded analysis limits.", path);
                    }
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "XLSX workbook is encrypted, corrupt, or not a valid ZIP package.", ex.Message, ex);
        }
    }

    private static XlsxSheetEntry ResolveSheet(List<XlsxSheetEntry> entries, Workbook workbook, string requestedSheet, string path)
    {
        var requested = NormalizeSheetName(requestedSheet);
        if (requested.Length != 0)
        {
            var matches = entries.Where(entry => string.Equals(NormalizeSheetName(entry.Name), requested, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
            {
                throw Invalid("The requested XLSX sheet was not found or is ambiguous.", path);
            }

            return matches[0];
        }

        var active = workbook.Descendants<WorkbookView>().FirstOrDefault()?.ActiveTab?.Value;
        var candidates = entries.Where(static entry => entry.State == "VISIBLE").ToList();
        if (candidates.Count == 0)
        {
            candidates = entries;
        }

        return candidates.FirstOrDefault(entry => active.HasValue && entry.Index == active.Value) ?? candidates[0];
    }

    private static List<string> ReadSharedStrings(WorkbookPart workbookPart, string path)
    {
        var table = workbookPart.SharedStringTablePart?.SharedStringTable;
        if (table is null)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var item in table.Elements<SharedStringItem>())
        {
            if (result.Count >= MaxSharedStrings)
            {
                throw Invalid("XLSX contains too many shared strings for bounded analysis.", path);
            }

            result.Add(string.Concat(item.Descendants<Text>().Select(static text => text.Text)));
        }

        return result;
    }

    private static HashSet<int> ReadDateStyles(WorkbookPart workbookPart, string path)
    {
        var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;
        if (stylesheet?.CellFormats is null)
        {
            return [];
        }

        var customDateIds = new HashSet<uint>();
        foreach (var format in stylesheet.NumberingFormats?.Elements<NumberingFormat>() ?? Enumerable.Empty<NumberingFormat>())
        {
            if (format.NumberFormatId?.Value is { } id && IsDateCustomFormat(format.FormatCode?.Value ?? string.Empty))
            {
                customDateIds.Add(id);
            }
        }

        var formats = stylesheet.CellFormats.Elements<CellFormat>().ToList();
        if (formats.Count > MaxStyleRecords)
        {
            throw Invalid("XLSX contains too many cell format records for bounded analysis.", path);
        }

        var result = new HashSet<int>();
        for (var index = 0; index < formats.Count; index++)
        {
            var format = formats[index];
            if (format.ApplyNumberFormat?.Value == false)
            {
                continue;
            }

            var id = format.NumberFormatId?.Value ?? 0;
            if (id is 14 or 15 or 16 or 17 or 22 || customDateIds.Contains(id))
            {
                result.Add(index);
            }
        }

        return result;
    }

    private static bool IsDateCustomFormat(string formatCode)
    {
        var positive = formatCode.Split(';', 2)[0];
        positive = QuotedFormatLiteral().Replace(positive, string.Empty);
        positive = EscapedFormatCharacter().Replace(positive, string.Empty);
        positive = BracketedFormatMetadata().Replace(positive, string.Empty);
        return DateFormatToken().IsMatch(positive);
    }

    private static XlsxTableData ReadWorksheet(WorksheetPart worksheetPart, List<string> sharedStrings, HashSet<int> dateStyles, bool date1904, List<XlsxSheetEntry> entries, XlsxSheetEntry selected, string path, CancellationToken cancellationToken)
    {
        var sheetData = worksheetPart.Worksheet?.GetFirstChild<SheetData>() ?? throw Invalid("The selected XLSX sheet has no sheetData.", path);
        var records = new List<(int RowIndex, XlsxRowRecord Record)>();
        var rowPositions = new HashSet<int>();
        var emptyRows = 0;
        var rowScanTruncated = false;
        var cellScanTruncated = false;
        var formulaCells = 0;
        var uncachedFormulaCells = 0;
        var errorCells = 0;
        var styledDateCells = 0;
        var rowEvents = 0;
        var cellEvents = 0;
        var previousRowIndex = 0;
        var stop = false;
        foreach (var row in sheetData.Elements<Row>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            rowEvents++;
            if (rowEvents > MaxRowEvents)
            {
                rowScanTruncated = true;
                break;
            }

            var rowIndex = row.RowIndex?.Value is { } rowNumber && rowNumber <= int.MaxValue ? (int)rowNumber : previousRowIndex + 1;
            if (rowIndex <= 0 || rowIndex > 1048576 || !rowPositions.Add(rowIndex))
            {
                throw Invalid("XLSX contains an invalid or duplicate row coordinate.", path);
            }

            previousRowIndex = rowIndex;
            var sparse = new Dictionary<int, string>();
            var digestSparse = new Dictionary<int, string>();
            var structuralPositions = new HashSet<int>();
            var sequentialColumn = 1;
            foreach (var cell in row.Elements<Cell>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                cellEvents++;
                if (cellEvents > MaxCellEvents)
                {
                    cellScanTruncated = true;
                    stop = true;
                    break;
                }

                int column;
                var reference = cell.CellReference?.Value ?? string.Empty;
                if (reference.Length != 0)
                {
                    var coordinate = CellReferencePattern().Match(reference);
                    if (!coordinate.Success || !int.TryParse(coordinate.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var referenceRow) || referenceRow != rowIndex)
                    {
                        throw Invalid("XLSX contains an inconsistent cell coordinate.", path);
                    }

                    column = ColumnIndex(coordinate.Groups[1].Value);
                }
                else
                {
                    column = sequentialColumn;
                }

                if (column <= 0 || column > 16384 || sparse.ContainsKey(column))
                {
                    throw Invalid("XLSX contains an invalid or duplicate cell coordinate.", path);
                }

                var scalar = ReadCell(cell, sharedStrings, dateStyles, date1904, path);
                if (scalar.StyledDate)
                {
                    styledDateCells++;
                }

                if (scalar.HasFormula)
                {
                    formulaCells++;
                    if (scalar.Display.Length == 0)
                    {
                        uncachedFormulaCells++;
                        structuralPositions.Add(column);
                    }
                }

                if (scalar.IsError)
                {
                    errorCells++;
                    if (scalar.Display.Length == 0)
                    {
                        structuralPositions.Add(column);
                    }
                }

                sparse[column] = scalar.Display;
                digestSparse[column] = scalar.RawScalar;
                sequentialColumn = column + 1;
            }

            if (stop)
            {
                break;
            }

            var record = SparseRecord(sparse, structuralPositions, digestSparse);
            if (record is null)
            {
                emptyRows++;
            }
            else
            {
                records.Add((rowIndex, record));
            }
        }

        return new XlsxTableData(
            records.OrderBy(static item => item.RowIndex).Select(static item => item.Record).ToList(),
            emptyRows,
            rowScanTruncated,
            cellScanTruncated,
            formulaCells,
            uncachedFormulaCells,
            errorCells,
            styledDateCells,
            entries,
            selected);
    }

    private static CellScalar ReadCell(Cell cell, List<string> sharedStrings, HashSet<int> dateStyles, bool date1904, string path)
    {
        var hasFormula = cell.CellFormula is not null;
        var raw = cell.CellValue?.Text ?? string.Empty;
        string value;
        var numericType = cell.DataType is null || cell.DataType.Value == CellValues.Number;
        if (cell.DataType?.Value == CellValues.InlineString)
        {
            value = string.Concat(cell.InlineString?.Descendants<Text>().Select(static text => text.Text) ?? Enumerable.Empty<string>());
        }
        else if (cell.DataType?.Value == CellValues.SharedString)
        {
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0 || index >= sharedStrings.Count)
            {
                throw Invalid("XLSX shared-string index is corrupt or outside the bounded string table.", path);
            }

            value = sharedStrings[index];
        }
        else if (cell.DataType?.Value == CellValues.Boolean)
        {
            value = raw == "1" ? "true" : raw == "0" ? "false" : raw;
        }
        else
        {
            value = raw;
        }

        var display = value;
        var styledDate = false;
        if (numericType && value.Length != 0 && cell.StyleIndex?.Value is { } styleIndex && styleIndex <= int.MaxValue && dateStyles.Contains((int)styleIndex) && TryConvertExcelSerial(value, date1904, out var converted))
        {
            display = FormatExcelDate(converted);
            styledDate = display != value;
        }

        return new CellScalar(display, value, hasFormula, cell.DataType?.Value == CellValues.Error, styledDate);
    }

    private static bool TryConvertExcelSerial(string value, bool date1904, out DateTime converted)
    {
        converted = default;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
        {
            return false;
        }

        DateTime epoch;
        if (date1904)
        {
            if (number < 0 || number >= 2957004)
            {
                return false;
            }

            epoch = new DateTime(1904, 1, 1);
        }
        else
        {
            if (number <= 60 || number >= 2958466)
            {
                return false;
            }

            epoch = new DateTime(1899, 12, 30);
        }

        try
        {
            converted = epoch.AddDays(number);
            return converted.Year is >= 1900 and <= 9999;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static string FormatExcelDate(DateTime value)
    {
        if (value.TimeOfDay == TimeSpan.Zero)
        {
            return value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return value.Ticks % 10000000 == 0
            ? value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
    }

    private static XlsxRowRecord? SparseRecord(Dictionary<int, string> cells, HashSet<int> structuralPositions, Dictionary<int, string> digestCells)
    {
        if (!cells.Values.Any(static value => !string.IsNullOrWhiteSpace(value)) && structuralPositions.Count == 0)
        {
            return null;
        }

        var material = cells.Where(static pair => pair.Value.Length != 0).ToDictionary(static pair => pair.Key, static pair => pair.Value);
        var digestMaterial = digestCells.Where(static pair => pair.Value.Length != 0).ToDictionary(static pair => pair.Key, static pair => pair.Value);
        if (material.Count == 0 && structuralPositions.Count == 0)
        {
            return null;
        }

        var width = material.Keys.Concat(digestMaterial.Keys).Concat(structuralPositions).Max();
        var denseWidth = Math.Min(width, MaxColumns);
        var dense = Enumerable.Repeat(string.Empty, denseWidth).ToList();
        foreach (var (column, value) in material)
        {
            if (column is >= 1 and <= MaxColumns)
            {
                dense[column - 1] = value;
            }
        }

        return new XlsxRowRecord(dense, width, SparseRowDigest(digestMaterial, structuralPositions));
    }

    private static string SparseRowDigest(Dictionary<int, string> cells, HashSet<int> structuralPositions)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var items = cells.Where(static pair => pair.Value.Length != 0).OrderBy(static pair => pair.Key).ToList();
        var positions = structuralPositions.Order().ToList();
        AppendInt32(hash, items.Count);
        AppendInt32(hash, positions.Count);
        foreach (var (column, value) in items)
        {
            hash.AppendData([0]);
            AppendInt32(hash, column);
            var raw = Encoding.UTF8.GetBytes(value);
            AppendInt32(hash, raw.Length);
            hash.AppendData(raw);
        }

        foreach (var column in positions)
        {
            hash.AppendData([1]);
            AppendInt32(hash, column);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToUpperInvariant();
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> integer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(integer, value);
        hash.AppendData(integer);
    }

    private static int ColumnIndex(string letters)
    {
        var value = 0;
        foreach (var character in letters)
        {
            value = value * 26 + (char.ToUpperInvariant(character) - 'A' + 1);
        }

        return value;
    }

    private static string NormalizeSheetName(string value) => string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static ArtasException Invalid(string message, string path) => new(ArtasErrorCode.InvalidInput, message, path);

    [GeneratedRegex("^([A-Za-z]{1,3})(\\d{1,7})$")]
    private static partial Regex CellReferencePattern();

    [GeneratedRegex("\"(?:[^\"]|\"\")*\"")]
    private static partial Regex QuotedFormatLiteral();

    [GeneratedRegex("\\\\.")]
    private static partial Regex EscapedFormatCharacter();

    [GeneratedRegex("\\[[^\\]]*\\]")]
    private static partial Regex BracketedFormatMetadata();

    [GeneratedRegex("(?:y{2,4}|d{1,4})", RegexOptions.IgnoreCase)]
    private static partial Regex DateFormatToken();

    private sealed record CellScalar(string Display, string RawScalar, bool HasFormula, bool IsError, bool StyledDate);
}

internal sealed record XlsxRowRecord(List<string> Cells, int Width, string Digest);

internal sealed record XlsxSheetEntry(int Index, string RelationshipId, string Name, string State);

internal sealed record XlsxTableData(
    List<XlsxRowRecord> Records,
    int EmptyRows,
    bool RowScanTruncated,
    bool CellScanTruncated,
    int FormulaCells,
    int UncachedFormulaCells,
    int ErrorCells,
    int StyledDateCells,
    List<XlsxSheetEntry> Entries,
    XlsxSheetEntry Selected);
