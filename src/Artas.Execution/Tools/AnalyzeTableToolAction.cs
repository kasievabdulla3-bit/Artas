using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Artas.Core.Errors;
using Artas.Core.Formatting;
using Artas.Core.Paths;
using Artas.Core.Security;
using Artas.Core.Tools;

namespace Artas.Execution.Tools;

public sealed partial class AnalyzeTableToolAction : IToolAction
{
    private const int MaxFileBytes = 5 * 1024 * 1024;
    private const int MaxRows = 20000;
    private const int MaxRowEvents = 21000;
    private const int MaxColumns = 50;
    private const int MaxReportColumns = 8;
    private const int MaxUniquePerColumn = 1000;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(2);

    public ToolDefinition Definition { get; } = new("analyze_table", "Analyze bounded CSV/TSV/TXT/XLSX tables deterministically and locally without executing content or using an LLM.", ToolRiskLevel.ReadOnly, false, false, false);

    public Task<ToolValidationResult> ValidateAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        return Task.FromResult(TryResolveTable(request, out var path, out _, out var error)
            ? ToolValidationResult.Allowed(path)
            : ToolValidationResult.Blocked(error!));
    }

    public async Task<ToolExecutionResult> ExecuteAsync(ToolExecutionRequest request, CancellationToken cancellationToken)
    {
        if (!TryResolveTable(request, out var path, out var sheet, out var error))
        {
            return ToolExecutionResult.Blocked(error!);
        }

        try
        {
            var report = await Task.Run(() => AnalyzeAsync(path!, sheet ?? string.Empty, cancellationToken), cancellationToken).ConfigureAwait(false);
            var lines = report.Lines;
            return ToolExecutionResult.Success(lines[0], string.Join('\n', lines));
        }
        catch (OperationCanceledException)
        {
            return ToolExecutionResult.Cancelled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArtasException or InvalidOperationException)
        {
            return ToolExecutionResult.Failed("Table analysis failed safely.", ex.Message);
        }
    }

    private static async Task<TableReport> AnalyzeAsync(string path, string sheetName, CancellationToken cancellationToken)
    {
        var before = new FileInfo(path);
        before.Refresh();
        var beforeLength = before.Length;
        var beforeWriteTicks = before.LastWriteTimeUtc.Ticks;
        var xlsx = Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
        List<RowRecord> records;
        int emptyRows;
        bool rowScanTruncated;
        bool fileTruncated = false;
        bool cellScanTruncated = false;
        string sourceName;
        XlsxTableData? xlsxData = null;
        if (xlsx)
        {
            xlsxData = XlsxTableReader.Read(path, sheetName, cancellationToken);
            records = xlsxData.Records.Select(static record => new RowRecord(record.Cells, record.Width, record.Digest)).ToList();
            emptyRows = xlsxData.EmptyRows;
            rowScanTruncated = xlsxData.RowScanTruncated;
            cellScanTruncated = xlsxData.CellScanTruncated;
            sourceName = $"xlsx sheet «{RedactDisplay(xlsxData.Selected.Name, 100)}»";
        }
        else
        {
            byte[] raw;
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 128 * 1024, FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                var buffer = new byte[MaxFileBytes + 1];
                var offset = 0;
                while (offset < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    offset += read;
                }

                raw = buffer.Take(offset).ToArray();
            }

            fileTruncated = raw.Length > MaxFileBytes;
            if (fileTruncated)
            {
                raw = raw.Take(MaxFileBytes).ToArray();
            }

            var text = DecodeTable(raw);
            if (text is null)
            {
                throw new ArtasException(ArtasErrorCode.InvalidInput, "The file looks binary; deterministic table analysis was not attempted.", path);
            }

            var (delimiter, delimiterName) = ChooseDelimiter(text, Path.GetExtension(path));
            var (rows, delimiterRowScanTruncated) = ParseRows(text, delimiter);
            emptyRows = rows.Count(static row => row.All(static cell => string.IsNullOrWhiteSpace(cell)));
            rowScanTruncated = delimiterRowScanTruncated;
            sourceName = delimiterName;
            records = rows.Where(static row => row.Any(static cell => !string.IsNullOrWhiteSpace(cell))).Select(static row => new RowRecord(row.Take(MaxColumns).ToList(), row.Count, RowDigest(row))).ToList();
        }

        var after = new FileInfo(path);
        after.Refresh();
        var unstable = !after.Exists || beforeLength != after.Length || beforeWriteTicks != after.LastWriteTimeUtc.Ticks;
        if (records.Count == 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "The table has no non-empty rows to analyze.", path);
        }

        var started = DateTime.UtcNow;
        var header = LooksLikeHeader(records[0].Cells, records.Skip(1).Take(39).Select(static record => record.Cells).ToList());
        var headers = header ? records[0].Cells.Select(static cell => cell.Trim()).ToList() : [];
        var data = records.Skip(header ? 1 : 0).ToList();
        var rowTruncated = rowScanTruncated;
        if (data.Count > MaxRows)
        {
            data = data.Take(MaxRows).ToList();
            rowTruncated = true;
        }

        if (data.Count == 0)
        {
            throw new ArtasException(ArtasErrorCode.InvalidInput, "The table contains only a header row; there is no data to analyze.", path);
        }

        var widthCounts = data.GroupBy(static record => record.Width).ToDictionary(static group => group.Key, static group => group.Count());
        var modalWidth = widthCounts.OrderByDescending(static pair => pair.Value).ThenBy(static pair => pair.Key).First().Key;
        var maxWidth = widthCounts.Keys.Max();
        var width = Math.Min(maxWidth, MaxColumns);
        var extraColumns = Math.Max(0, maxWidth - MaxColumns);
        var shortRows = data.Count(record => record.Width < modalWidth);
        var longRows = data.Count(record => record.Width > modalWidth);
        var rowHashes = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = 0;
        foreach (var record in data)
        {
            if (!rowHashes.Add(record.Digest))
            {
                duplicates++;
            }
        }

        var columnStats = new List<ColumnStat>();
        for (var index = 0; index < width; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTime.UtcNow - started > ScanBudget)
            {
                break;
            }

            var values = data.Select(record => index < record.Cells.Count ? record.Cells[index] : string.Empty).ToList();
            var nonempty = values.Where(static value => !string.IsNullOrWhiteSpace(value)).ToList();
            var missing = values.Count - nonempty.Count;
            var kinds = new Dictionary<string, int>(StringComparer.Ordinal);
            var unique = new HashSet<string>(StringComparer.Ordinal);
            var uniqueTruncated = false;
            var topValues = new Dictionary<string, int>(StringComparer.Ordinal);
            var numbers = new List<double>();
            var dates = new List<DateTime>();
            var boolTrue = 0;
            var boolFalse = 0;
            var shapeCache = new Dictionary<string, ScalarShape>(StringComparer.Ordinal);
            foreach (var value in nonempty)
            {
                if (unique.Count < MaxUniquePerColumn)
                {
                    unique.Add(value);
                }
                else if (!unique.Contains(value))
                {
                    uniqueTruncated = true;
                }

                topValues[value] = topValues.TryGetValue(value, out var topCount) ? topCount + 1 : 1;
                if (!shapeCache.TryGetValue(value, out var shape))
                {
                    shape = ClassifyScalar(value);
                    shapeCache[value] = shape;
                }

                kinds[shape.Kind] = kinds.TryGetValue(shape.Kind, out var kindCount) ? kindCount + 1 : 1;
                if (shape.Number is { } number)
                {
                    numbers.Add(number);
                }

                if (shape.Date is { } date)
                {
                    dates.Add(date);
                }

                if (shape.Boolean is { } boolean)
                {
                    if (boolean)
                    {
                        boolTrue++;
                    }
                    else
                    {
                        boolFalse++;
                    }
                }
            }

            var dominant = "empty";
            var detail = string.Empty;
            if (nonempty.Count != 0)
            {
                var (kind, count) = kinds.OrderByDescending(static pair => pair.Value).ThenBy(static pair => pair.Key, StringComparer.Ordinal).First();
                dominant = count / (double)nonempty.Count >= .8 ? kind : "mixed";
                if (dominant == "numeric")
                {
                    detail = $"min {FormatNumber(numbers.Min())}, max {FormatNumber(numbers.Max())}, mean {FormatNumber(KahanMean(numbers))}";
                    if (numbers.Count != nonempty.Count)
                    {
                        detail += $"; numeric n {numbers.Count}/{nonempty.Count}";
                    }
                }
                else if (dominant == "date")
                {
                    detail = $"min {FormatDate(dates.Min())}, max {FormatDate(dates.Max())}";
                    if (dates.Count != nonempty.Count)
                    {
                        detail += $"; date n {dates.Count}/{nonempty.Count}";
                    }
                }
                else if (dominant == "bool")
                {
                    detail = $"true {boolTrue}, false {boolFalse}";
                    if (boolTrue + boolFalse != nonempty.Count)
                    {
                        detail += $"; bool n {boolTrue + boolFalse}/{nonempty.Count}";
                    }
                }
                else if (dominant is "text" or "mixed")
                {
                    var tops = topValues.OrderByDescending(static pair => pair.Value).ThenBy(static pair => pair.Key, StringComparer.Ordinal).Take(3).Select(static pair => $"«{RedactDisplay(pair.Key)}» ×{pair.Value}");
                    detail = "frequent: " + string.Join(", ", tops);
                }
            }

            var name = index < headers.Count && !string.IsNullOrWhiteSpace(headers[index]) ? headers[index] : $"Column {index + 1}";
            columnStats.Add(new ColumnStat(RedactDisplay(name, 100), dominant, nonempty.Count, missing, unique.Count, uniqueTruncated, detail));
        }

        var timedOut = columnStats.Count < width;
        var lines = new List<string>
        {
            $"Table analysis: {ExternalTextSanitizer.SanitizeSingleLine(path, 1000)}",
            $"Analyzed data rows: {data.Count}; maximum columns: {maxWidth}; modal row width: {modalWidth}; source: {sourceName}; header: {(header ? "yes" : "no/not proven")}.",
            $"Exact duplicate rows in analyzed portion: {duplicates}; empty rows skipped: {emptyRows}; file size: {beforeLength} bytes.",
        };
        if (xlsxData is not null)
        {
            lines.Add($"XLSX: formulas are never executed and only cached scalar values are used; formula cells {xlsxData.FormulaCells}, without cached value {xlsxData.UncachedFormulaCells}, error cells {xlsxData.ErrorCells}.");
            lines.Add($"XLSX date styles: {xlsxData.StyledDateCells} conservatively recognized date-formatted numeric cells were shown as ISO date/time for statistics; duplicate proof uses raw cached scalar values.");
            lines.Add("XLSX boundaries: other number formats/styles are not interpreted; duplicate comparison uses cached scalar values and uncached-cell positions rather than formula text; physically absent sparse rows are not explicit empty rows.");
            var visible = xlsxData.Entries.Count(static entry => entry.State == "VISIBLE");
            var otherVisibleEntries = xlsxData.Entries.Where(entry => entry.Index != xlsxData.Selected.Index && entry.State == "VISIBLE").ToList();
            var otherVisible = otherVisibleEntries.Select(static entry => RedactDisplay(entry.Name, 60)).Take(4).ToList();
            var workbookLine = $"XLSX workbook: sheets {xlsxData.Entries.Count}, visible {visible}, hidden {xlsxData.Entries.Count - visible}; exactly one selected sheet is analyzed.";
            if (otherVisible.Count != 0)
            {
                workbookLine += " Other visible sheets are not included in this answer: " + string.Join(", ", otherVisible.Select(static name => $"«{name}»")) + (otherVisibleEntries.Count > otherVisible.Count ? " and others." : ".");
            }

            if (xlsxData.Selected.State != "VISIBLE")
            {
                workbookLine += " The selected sheet is marked hidden in workbook metadata.";
            }

            lines.Add(workbookLine);
        }

        if (shortRows != 0 || longRows != 0)
        {
            lines.Add($"Ragged rows: shorter than modal width {shortRows}, longer {longRows}; absent cells count as missing.");
        }

        foreach (var stat in columnStats.Take(MaxReportColumns))
        {
            var uniqueNote = stat.UniqueTruncated ? $"unique≥{stat.Unique}" : $"unique {stat.Unique}";
            lines.Add($"• {stat.Name}: {stat.Kind}, filled {stat.NonEmpty}, empty {stat.Missing}, {uniqueNote}{(stat.Detail.Length == 0 ? string.Empty : "; " + stat.Detail)}");
        }

        if (columnStats.Count > MaxReportColumns)
        {
            lines.Add($"Showing first {MaxReportColumns} columns of {columnStats.Count}; remaining columns are omitted from the short output.");
        }

        var boundaries = new List<string>();
        if (fileTruncated)
        {
            boundaries.Add("file truncated to 5 MiB");
        }

        if (rowTruncated)
        {
            boundaries.Add($"row scan limited to {MaxRowEvents} logical rows and {MaxRows} data rows");
        }

        if (cellScanTruncated)
        {
            boundaries.Add("XLSX cell scan stopped after 200000 cell events");
        }

        if (extraColumns != 0)
        {
            boundaries.Add($"only first {MaxColumns} columns analyzed out of about {maxWidth}");
        }

        if (timedOut)
        {
            boundaries.Add("some columns skipped by the time budget");
        }

        if (unstable)
        {
            boundaries.Add("file changed during analysis, so statistics may describe a mixed snapshot");
        }

        lines.Add(boundaries.Count == 0
            ? "Analysis boundaries: base resource limits were not reached; types and headers are deterministic heuristics, not a database schema."
            : "Analysis boundaries: " + string.Join("; ", boundaries) + ".");
        return new TableReport(lines);
    }

    private static bool TryResolveTable(ToolExecutionRequest request, out string? resolved, out string? sheetName, out string? error)
    {
        resolved = null;
        sheetName = null;
        error = null;
        if (!request.Intent.Arguments.TryGetValue("path", out var raw) || raw?.ToString() is not { } input || string.IsNullOrWhiteSpace(input) || input.Any(char.IsControl))
        {
            error = "analyze_table requires an explicit table file path.";
            return false;
        }

        var requestedSheet = string.Empty;
        if (request.Intent.Arguments.TryGetValue("sheet", out var sheetRaw) && sheetRaw?.ToString() is { } sheetInput)
        {
            if (sheetInput.Any(char.IsControl))
            {
                error = "XLSX sheet selection must not contain control characters.";
                return false;
            }

            requestedSheet = sheetInput.Trim();
        }

        try
        {
            var candidate = Path.IsPathRooted(input)
                ? Path.GetFullPath(input)
                : request.TrustedRoot is null
                    ? throw new InvalidOperationException("Relative table paths require a trusted project folder.")
                    : SafePathResolver.ResolveWithin(request.TrustedRoot, input, mustExist: true);
            if (Path.IsPathRooted(input))
            {
                candidate = PathLinkResolver.ResolveExistingLinks(candidate) ?? candidate;
            }

            SensitivePathGuard.EnsureNotSensitive(candidate);
            var suffix = Path.GetExtension(candidate);
            var xlsx = suffix.Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
            if (!xlsx && requestedSheet.Length != 0)
            {
                error = "Sheet selection applies only to native XLSX workbooks; it is not guessed for delimiter text files.";
                return false;
            }

            if (!xlsx && !suffix.Equals(".csv", StringComparison.OrdinalIgnoreCase) && !suffix.Equals(".tsv", StringComparison.OrdinalIgnoreCase) && !suffix.Equals(".txt", StringComparison.OrdinalIgnoreCase))
            {
                error = "Deterministic table analysis currently supports CSV/TSV/TXT delimiter files and native XLSX workbooks; other formats are not guessed.";
                return false;
            }

            if (!File.Exists(candidate) || (File.GetAttributes(candidate) & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
            {
                error = "Table path is not an ordinary existing file.";
                return false;
            }


            resolved = candidate;
            sheetName = requestedSheet;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArtasException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? DecodeTable(byte[] raw)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            if (raw.Length >= 2 && raw[0] == 0xff && raw[1] == 0xfe)
            {
                return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
            }

            if (raw.Length >= 2 && raw[0] == 0xfe && raw[1] == 0xff)
            {
                return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
            }

            if (raw.Take(Math.Min(4096, raw.Length)).Any(static b => b == 0))
            {
                return null;
            }

            try
            {
                return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(1251).GetString(raw);
            }
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static (char Delimiter, string Name) ChooseDelimiter(string text, string suffix)
    {
        var sample = text[..Math.Min(8192, text.Length)];
        var best = (suffix.Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',', -1);
        foreach (var delimiter in new[] { ',', ';', '\t', '|' })
        {
            var (rows, _) = ParseRows(sample, delimiter, maxRowEvents: 30);
            var widths = rows.Where(static row => row.Count != 0).Select(static row => row.Count).ToList();
            if (widths.Count == 0)
            {
                continue;
            }

            var modeWidth = widths.GroupBy(static width => width).OrderByDescending(static group => group.Count()).ThenBy(static group => group.Key).First().Key;
            var multi = widths.Count(static width => width > 1);
            var consistent = widths.Count(width => width == modeWidth);
            var score = multi * 20 + consistent * 3 + modeWidth;
            if (score > best.Item2)
            {
                best = (delimiter, score);
            }
        }

        var name = best.Item1 switch
        {
            ',' => "comma",
            ';' => "semicolon",
            '\t' => "tab",
            '|' => "pipe",
            _ => best.Item1.ToString(),
        };
        return (best.Item1, name);
    }

    private static (List<List<string>> Rows, bool Truncated) ParseRows(string text, char delimiter, int maxRowEvents = MaxRowEvents)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;
        var quoteCanOpen = true;
        var truncated = false;
        var index = 0;
        while (index < text.Length)
        {
            if (rows.Count >= maxRowEvents)
            {
                truncated = true;
                break;
            }

            var current = text[index];
            if (inQuotes)
            {
                if (current == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        cell.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(current);
                }
            }
            else if (current == '"' && quoteCanOpen)
            {
                inQuotes = true;
                quoteCanOpen = false;
            }
            else if (current == delimiter)
            {
                row.Add(cell.ToString());
                cell.Clear();
                quoteCanOpen = true;
            }
            else if (current is '\r' or '\n')
            {
                if (current == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }

                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = [];
                quoteCanOpen = true;
            }
            else
            {
                cell.Append(current);
                quoteCanOpen = false;
            }

            index++;
        }

        if (!truncated && (cell.Length != 0 || row.Count != 0 || inQuotes))
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return (rows, truncated);
    }

    private static bool LooksLikeHeader(List<string> first, List<List<string>> dataRows)
    {
        if (first.Count == 0 || dataRows.Count == 0)
        {
            return false;
        }

        var normalized = first.Select(static cell => string.Join(' ', cell.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant()).ToList();
        if (normalized.Any(static cell => cell.Length == 0) || normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Count)
        {
            return false;
        }

        var kinds = first.Select(static cell => ClassifyScalar(cell).Kind).ToList();
        if (kinds.Count(static kind => kind == "text") < Math.Max(1, kinds.Count / 2))
        {
            return false;
        }

        foreach (var row in dataRows.Take(20))
        {
            for (var index = 0; index < Math.Min(row.Count, first.Count); index++)
            {
                if (ClassifyScalar(row[index]).Kind is "numeric" or "date" or "bool" && kinds[index] == "text")
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ScalarShape ClassifyScalar(string value)
    {
        var text = value.Trim();
        if (text.Length == 0)
        {
            return new ScalarShape("empty", null, null, null);
        }

        if (TryParseNumber(text, out var number))
        {
            return new ScalarShape("numeric", number, null, null);
        }

        if (TryParseDate(text, out var date))
        {
            return new ScalarShape("date", null, date, null);
        }

        var upper = text.ToUpperInvariant();
        if (upper is "TRUE" or "YES" or "ДА")
        {
            return new ScalarShape("bool", null, null, true);
        }

        if (upper is "FALSE" or "NO" or "НЕТ")
        {
            return new ScalarShape("bool", null, null, false);
        }

        return new ScalarShape("text", null, null, null);
    }

    private static bool TryParseNumber(string value, out double number)
    {
        number = 0;
        var text = value.Replace("\u00a0", " ", StringComparison.Ordinal);
        if (text.Length > 80)
        {
            return false;
        }

        if (text.Contains(' ', StringComparison.Ordinal))
        {
            if (!GroupedNumberPattern().IsMatch(text))
            {
                return false;
            }

            text = text.Replace(" ", string.Empty, StringComparison.Ordinal);
        }

        if (text.Contains(',', StringComparison.Ordinal) && !text.Contains('.', StringComparison.Ordinal) && text.Count(static c => c == ',') == 1)
        {
            text = text.Replace(',', '.');
        }

        if (!NumberPattern().IsMatch(text) || !double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number))
        {
            return false;
        }

        return double.IsFinite(number);
    }

    private static bool TryParseDate(string text, out DateTime date)
    {
        date = default;
        var iso = IsoDatePattern().Match(text);
        if (iso.Success)
        {
            return DateTime.TryParseExact(iso.Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date);
        }

        var dmy = DmyDatePattern().Match(text);
        if (dmy.Success)
        {
            return DateTime.TryParseExact(text, "d.M.yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date);
        }

        var dateTime = IsoDateTimePattern().Match(text);
        if (dateTime.Success)
        {
            var normalized = text.Replace('T', ' ');
            var dot = normalized.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0)
            {
                var fractionLength = normalized.Length - dot - 1;
                normalized += new string('0', 6 - fractionLength);
            }

            return DateTime.TryParseExact(normalized, ["yyyy-MM-dd H:mm", "yyyy-MM-dd H:mm:ss", "yyyy-MM-dd H:mm:ss.ffffff"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date);
        }

        return false;
    }

    private static string RowDigest(List<string> row)
    {
        using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendInt(incremental, row.Count);
        foreach (var cell in row)
        {
            var bytes = Encoding.UTF8.GetBytes(cell);
            AppendInt(incremental, bytes.Length);
            incremental.AppendData(bytes);
        }

        return Convert.ToHexString(incremental.GetHashAndReset());
    }

    private static void AppendInt(IncrementalHash hash, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        hash.AppendData(bytes);
    }

    private static double KahanMean(List<double> values)
    {
        double sum = 0;
        double compensation = 0;
        foreach (var value in values)
        {
            var y = value - compensation;
            var t = sum + y;
            compensation = t - sum - y;
            sum = t;
        }

        return sum / values.Count;
    }

    private static string FormatNumber(double value) => value.ToString("G8", System.Globalization.CultureInfo.InvariantCulture);

    private static string FormatDate(DateTime value) => value.TimeOfDay == TimeSpan.Zero ? value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : value.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static string RedactDisplay(string value, int limit = 120) => ExternalTextSanitizer.SanitizeSingleLine(SecretTextRedactor.Redact(value), limit);

    private sealed record RowRecord(List<string> Cells, int Width, string Digest);
    private sealed record ScalarShape(string Kind, double? Number, DateTime? Date, bool? Boolean);
    private sealed record ColumnStat(string Name, string Kind, int NonEmpty, int Missing, int Unique, bool UniqueTruncated, string Detail);
    private sealed record TableReport(List<string> Lines);

    [GeneratedRegex(@"^[+-]?(?:\d+(?:\.\d+)?|\.\d+)(?:[eE][+-]?\d+)?$")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^[+-]?\d{1,3}(?: \d{3})+(?:[.,]\d+)?(?:[eE][+-]?\d+)?$")]
    private static partial Regex GroupedNumberPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex IsoDatePattern();

    [GeneratedRegex(@"^\d{1,2}\.\d{1,2}\.\d{4}$")]
    private static partial Regex DmyDatePattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[ T]\d{1,2}:\d{2}(?::\d{2}(?:\.\d{1,6})?)?$")]
    private static partial Regex IsoDateTimePattern();
}
