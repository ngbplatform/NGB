using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Reporting;
using NGB.Runtime.Output;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Reporting;

public sealed partial class ReportXlsxExportService(TimeProvider? timeProvider = null) : IReportExportService, IStreamingReportExportService
{
    private const string WorksheetElement = "worksheet";
    private const string SheetDataElement = "sheetData";
    private const string MergeCellsElement = "mergeCells";
    private const string HeaderRole = "header";
    private static readonly XName CellReferenceAttribute = "r";
    private static readonly XName CellTypeAttribute = "t";
    private static readonly DateTime ExcelEpoch = new(1899, 12, 30, 0, 0, 0, DateTimeKind.Utc);

    private static readonly XNamespace NsSpreadsheet = XlsxFormat.Spreadsheet;
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public Task<byte[]> ExportXlsxAsync(ReportSheetDto sheet, string? worksheetTitle, CancellationToken ct)
    {
        if (sheet is null)
            throw new NgbArgumentRequiredException(nameof(sheet));

        ct.ThrowIfCancellationRequested();

        var safeWorksheetTitle = SanitizeWorksheetTitle(worksheetTitle ?? sheet.Meta?.Title);
        var export = BuildWorksheetExport(sheet);

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in BuildWorkbookParts([safeWorksheetTitle], sheet.Meta?.Title ?? safeWorksheetTitle))
            {
                WriteEntry(archive, path, content);
            }

            WriteEntry(archive, WorksheetPath(1), BuildWorksheetXml(export));
        }

        return Task.FromResult(stream.ToArray());
    }

    private static WorksheetExport BuildWorksheetExport(ReportSheetDto sheet)
    {
        var columns = sheet.Columns 
                      ?? throw new NgbInvariantViolationException("Report xlsx export requires sheet columns.");
        var dataRows = sheet.Rows;
        var headerRows = sheet.HeaderRows?.Count > 0
            ? sheet.HeaderRows
            : [BuildFlatHeaderRow(columns)];

        var exportRows = new List<WorksheetRow>(headerRows.Count + dataRows.Count);
        var merges = new List<string>();
        var occupied = new HashSet<string>(StringComparer.Ordinal);
        var rowIndex = 1;

        foreach (var row in headerRows)
        {
            exportRows.Add(BuildWorksheetRow(row, rowIndex++, columns.Count, merges, occupied));
        }

        foreach (var row in dataRows)
        {
            exportRows.Add(BuildWorksheetRow(row, rowIndex++, columns.Count, merges, occupied));
        }

        var frozenColumns = CountFrozenColumns(columns);
        return new WorksheetExport(exportRows, merges, columns.Count, headerRows.Count, frozenColumns);
    }

    private static WorksheetRow BuildWorksheetRow(
        ReportSheetRowDto row,
        int rowIndex,
        int totalColumns,
        ICollection<string> merges,
        ISet<string> occupied,
        ReportTemplateFormat? format = null)
    {
        var cells = new List<WorksheetCell>();
        var columnIndex = 1;

        foreach (var cell in row.Cells)
        {
            while (occupied.Contains(GetOccupiedKey(rowIndex, columnIndex)))
            {
                columnIndex++;
            }

            if (columnIndex > totalColumns)
                break;

            var colSpan = Math.Max(1, cell.ColSpan);
            var rowSpan = Math.Max(1, cell.RowSpan);
            var valueType = ReportValueTypes.Normalize(cell.ValueType);
            var styleId = format?.Style(row.RowKind, valueType) ?? ResolveStyleId(row.RowKind, valueType);
            cells.Add(new WorksheetCell(columnIndex, ConvertValue(cell, valueType), styleId));

            if (colSpan > 1 || rowSpan > 1)
            {
                var endColumn = columnIndex + colSpan - 1;
                var endRow = rowIndex + rowSpan - 1;
                merges.Add(GetRangeReference(columnIndex, rowIndex, endColumn, endRow));

                for (var r = rowIndex; r <= endRow; r++)
                {
                    for (var c = columnIndex; c <= endColumn; c++)
                    {
                        if (r == rowIndex && c == columnIndex)
                            continue;

                        occupied.Add(GetOccupiedKey(r, c));
                    }
                }
            }

            columnIndex += colSpan;
        }

        return new WorksheetRow(rowIndex, cells);
    }

    private static ReportSheetRowDto BuildFlatHeaderRow(IReadOnlyList<ReportSheetColumnDto> columns)
        => new(
            RowKind: ReportRowKind.Header,
            Cells: columns
                .Select(col => new ReportCellDto(
                    Display: col.Title,
                    ValueType: "string",
                    StyleKey: HeaderRole,
                    SemanticRole: HeaderRole))
                .ToList(),
            SemanticRole: HeaderRole);

    private static int CountFrozenColumns(IReadOnlyList<ReportSheetColumnDto> columns)
    {
        var explicitFrozen = columns.Count(x => x.IsFrozen);
        if (explicitFrozen > 0)
            return explicitFrozen;

        var implicitFrozen = 0;
        foreach (var column in columns)
        {
            if (!string.Equals(column.SemanticRole, "row-group", StringComparison.OrdinalIgnoreCase))
                break;

            implicitFrozen++;
        }

        return implicitFrozen;
    }

    private static CellExportValue ConvertValue(ReportCellDto cell, string valueType)
    {
        if (cell.Value is null && string.IsNullOrWhiteSpace(cell.Display))
            return CellExportValue.Blank();

        if (ReportValueTypes.IsTemporal(valueType) && TryConvertDateLike(cell, valueType, out var dateValue))
            return dateValue;

        if (ReportValueTypes.IsNumeric(valueType) && TryConvertNumeric(cell, valueType, out var numericValue))
            return numericValue;

        if (TryConvertBoolean(cell, out var boolValue))
            return boolValue;

        return CellExportValue.InlineString(cell.Display ?? ExtractString(cell.Value)!);
    }

    private static bool TryConvertNumeric(ReportCellDto cell, string valueType, out CellExportValue value)
    {
        if (TryGetDecimal(cell, out var decimalValue))
        {
            value = ReportValueTypes.IsIntegral(valueType)
                ? CellExportValue.Number(decimal.Truncate(decimalValue).ToString(CultureInfo.InvariantCulture))
                : CellExportValue.Number(decimalValue.ToString(CultureInfo.InvariantCulture));
            return true;
        }

        value = CellExportValue.Blank();
        return false;
    }

    private static bool TryConvertDateLike(ReportCellDto cell, string valueType, out CellExportValue value)
    {
        var raw = ExtractString(cell.Value) ?? cell.Display;
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = CellExportValue.Blank();
            return false;
        }

        if (valueType == ReportValueTypes.Time && TimeOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var timeOnly))
        {
            var serial = timeOnly.ToTimeSpan().TotalDays.ToString(CultureInfo.InvariantCulture);
            value = CellExportValue.Number(serial);
            return true;
        }

        if (valueType == ReportValueTypes.Date && DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateOnly))
        {
            var serial = ToExcelSerial(dateOnly.ToDateTime(TimeOnly.MinValue)).ToString(CultureInfo.InvariantCulture);
            value = CellExportValue.Number(serial);
            return true;
        }

        if (valueType == ReportValueTypes.DateTimeOffset
            && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            var serial = ToExcelSerial(dto.UtcDateTime).ToString(CultureInfo.InvariantCulture);
            value = CellExportValue.Number(serial);
            return true;
        }

        if (valueType == ReportValueTypes.DateTime
            && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
        {
            var serial = ToExcelSerial(dt).ToString(CultureInfo.InvariantCulture);
            value = CellExportValue.Number(serial);
            return true;
        }

        value = CellExportValue.Blank();
        return false;
    }

    private static bool TryConvertBoolean(ReportCellDto cell, out CellExportValue value)
    {
        if (cell.Value is { ValueKind: JsonValueKind.True or JsonValueKind.False } json)
        {
            value = CellExportValue.Boolean(json.GetBoolean());
            return true;
        }

        if (bool.TryParse(cell.Display, out var boolValue))
        {
            value = CellExportValue.Boolean(boolValue);
            return true;
        }

        value = CellExportValue.Blank();
        return false;
    }

    private static bool TryGetDecimal(ReportCellDto cell, out decimal value)
    {
        if (cell.Value is { } json)
        {
            if (json.ValueKind == JsonValueKind.Number && json.TryGetDecimal(out value))
                return true;

            if (json.ValueKind == JsonValueKind.String
                && decimal.TryParse(json.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
        }

        if (decimal.TryParse(cell.Display, NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            return true;

        value = 0m;
        return false;
    }

    private static string? ExtractString(JsonElement? value)
    {
        if (value is null)
            return null;

        return value.Value.ValueKind switch
        {
            JsonValueKind.String => value.Value.GetString(),
            JsonValueKind.Number => value.Value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.Value.ToString()
        };
    }

    private static double ToExcelSerial(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();

        return utc.Subtract(ExcelEpoch).TotalDays;
    }

    private static string BuildWorksheetXml(WorksheetExport export)
    {
        var worksheet = new XElement(
            NsSpreadsheet + WorksheetElement,
            new XAttribute(XNamespace.Xmlns + "r", XlsxFormat.OfficeRelationships),
            BuildSheetViews(export),
            new XElement(
                NsSpreadsheet + "sheetFormatPr",
                new XAttribute("defaultRowHeight", "15")),
            BuildColumnsXml(export.ColumnCount),
            new XElement(
                NsSpreadsheet + SheetDataElement,
                export.Rows.Select(BuildRowXml)));

        if (export.Merges.Count > 0)
        {
            worksheet.Add(new XElement(
                NsSpreadsheet + MergeCellsElement,
                new XAttribute("count", export.Merges.Count),
                export.Merges.Select(MergeCell)));
        }

        return ToXmlString(worksheet);
    }

    private static XElement BuildSheetViews(WorksheetExport export)
    {
        var topLeftCell = GetCellReference(Math.Max(1, export.FrozenColumnCount + 1), Math.Max(1, export.HeaderRowCount + 1));
        var pane = new XElement(
            NsSpreadsheet + "pane",
            new XAttribute("state", "frozen"),
            new XAttribute("topLeftCell", topLeftCell));

        if (export.FrozenColumnCount > 0)
            pane.Add(new XAttribute("xSplit", export.FrozenColumnCount));

        pane.Add(new XAttribute("ySplit", export.HeaderRowCount));

        pane.Add(new XAttribute("activePane", export.FrozenColumnCount > 0
            ? "bottomRight"
            : "bottomLeft"));

        return new XElement(
            NsSpreadsheet + "sheetViews",
            new XElement(
                NsSpreadsheet + "sheetView",
                new XAttribute("workbookViewId", 0),
                pane));
    }

    private static XElement BuildColumnsXml(int columnCount, double[]? widths = null)
        => new(
            NsSpreadsheet + "cols",
            Enumerable.Range(1, Math.Max(1, columnCount))
                .Select(index => new XElement(
                    NsSpreadsheet + "col",
                    new XAttribute("min", index),
                    new XAttribute("max", index),
                    new XAttribute("width", widths is null ? index <= 2 ? 22d : 16d : widths[Math.Min(index, widths.Length) - 1]),
                    new XAttribute("customWidth", 1))));

    private static XElement MergeCell(string reference)
        => new(NsSpreadsheet + "mergeCell", new XAttribute("ref", reference));

    private static XElement CreateRow(int index)
        => new(NsSpreadsheet + "row", new XAttribute(CellReferenceAttribute, index));

    private static XElement BuildRowXml(WorksheetRow row)
    {
        var element = CreateRow(row.RowIndex);
        element.Add(row.Cells.Select(cell => BuildCellXml(cell, row.RowIndex)));
        return element;
    }

    private static XElement BuildCellXml(WorksheetCell cell, int rowIndex)
    {
        var element = CreateCell(cell.ColumnIndex, rowIndex, cell.StyleId);
        switch (cell.Value.Kind)
        {
            case CellKind.Blank:
                break;
            case CellKind.Boolean:
                AddScalarValue(element, "b", cell.Value.RawValue);
                break;
            case CellKind.Number:
                AddScalarValue(element, null, cell.Value.RawValue);
                break;
            case CellKind.InlineString:
                element.SetAttributeValue(CellTypeAttribute, "inlineStr");
                element.Add(new XElement(NsSpreadsheet + "is", new XElement(NsSpreadsheet + "t", cell.Value.RawValue)));
                break;
        }

        return element;
    }

    private static XElement CreateCell(int column, int row, uint styleId)
        => new(NsSpreadsheet + "c", new XAttribute(CellReferenceAttribute, GetCellReference(column, row)), new XAttribute("s", styleId));

    private static void AddScalarValue(XElement cell, string? type, string? value)
    {
        cell.SetAttributeValue(CellTypeAttribute, type);
        cell.Add(new XElement(NsSpreadsheet + "v", value));
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, Utf8);
        writer.Write(content);
    }

    private static string ToXmlString(XElement root)
    {
        using var writer = new Utf8StringWriter();
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
        document.Save(writer, SaveOptions.DisableFormatting);
        return writer.ToString();
    }

    private static string GetRangeReference(int column, int row, int endColumn, int endRow)
        => $"{GetCellReference(column, row)}:{GetCellReference(endColumn, endRow)}";

    private static string GetCellReference(int columnIndex, int rowIndex)
        => $"{GetColumnName(columnIndex)}{rowIndex}";

    private static string GetColumnName(int columnIndex)
    {
        var dividend = columnIndex;
        var builder = new StringBuilder();
        while (dividend > 0)
        {
            var modulo = (dividend - 1) % XlsxFormat.ColumnAlphabetLength;
            builder.Insert(0, (char)('A' + modulo));
            dividend = (dividend - modulo - 1) / XlsxFormat.ColumnAlphabetLength;
        }

        return builder.ToString();
    }

    private static string GetOccupiedKey(int rowIndex, int columnIndex) => $"{rowIndex}:{columnIndex}";

    private static string SanitizeWorksheetTitle(string? title)
    {
        var raw = string.IsNullOrWhiteSpace(title) ? "Report" : title.Trim();
        var invalid = new[] { '\\', '/', '?', '*', '[', ']', ':' };
        foreach (var ch in invalid)
            raw = raw.Replace(ch, '-');

        return raw.Length > XlsxFormat.MaxWorksheetNameLength ? raw[..XlsxFormat.MaxWorksheetNameLength] : raw;
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Utf8;
    }

    private sealed record WorksheetExport(
        IReadOnlyList<WorksheetRow> Rows,
        IReadOnlyList<string> Merges,
        int ColumnCount,
        int HeaderRowCount,
        int FrozenColumnCount);

    private sealed record WorksheetRow(int RowIndex, IReadOnlyList<WorksheetCell> Cells);
    private sealed record WorksheetCell(int ColumnIndex, CellExportValue Value, uint StyleId);

    private sealed record CellExportValue(CellKind Kind, string RawValue)
    {
        public static CellExportValue Blank() => new(CellKind.Blank, string.Empty);
        public static CellExportValue InlineString(string value) => new(CellKind.InlineString, value);
        public static CellExportValue Number(string value) => new(CellKind.Number, value);
        public static CellExportValue Boolean(bool value) => new(CellKind.Boolean, value ? "1" : "0");
    }

    private enum CellKind
    {
        Blank = 0,
        InlineString = 1,
        Number = 2,
        Boolean = 3
    }
}
