using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using NGB.Runtime.Output;

namespace NGB.Runtime.Reporting;

internal sealed record DocumentWorkbookRow(TemplateRow Row, IReadOnlyDictionary<string, JsonElement> Values);

public sealed partial class ReportXlsxExportService
{
    internal async Task WriteDocumentAsync(
        Stream destination,
        OutputTemplate template,
        IReadOnlyList<DocumentWorkbookRow> rows,
        string title,
        CancellationToken ct)
    {
        await using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var name = SanitizeWorksheetTitle(title);
        foreach (var (path, content) in BuildWorkbookParts([name], name, document: template))
        {
            await WriteEntryAsync(archive, path, content, ct);
        }

        if (template.Image is { } logo)
        {
            await using var image = await archive.CreateEntry(LogoPath).OpenAsync(ct);
            await image.WriteAsync(logo.Bytes, ct);
        }

        await using var entry = await archive.CreateEntry(WorksheetPath(1), CompressionLevel.Fastest).OpenAsync(ct);
        await using var writer = XmlWriter.Create(entry, new XmlWriterSettings { Async = true, Encoding = Utf8 });
        await writer.WriteStartDocumentAsync();
        await writer.WriteStartElementAsync(null, WorksheetElement, NsSpreadsheet.NamespaceName);
        await BuildColumnsXml(template.Widths.Length, template.Widths).WriteToAsync(writer, ct);
        await writer.WriteStartElementAsync(null, SheetDataElement, NsSpreadsheet.NamespaceName);

        var merges = new List<string>();
        var index = 0;
        foreach (var (row, values) in rows)
        {
            ct.ThrowIfCancellationRequested();

            var xml = CreateRow(++index);
            SetRowHeight(xml, row.Height);

            foreach (var cell in row.Cells)
            {
                if (cell.ColumnSpan > 1 || cell.RowSpan > 1)
                    merges.Add(GetRangeReference(cell.Column, index, cell.Column + cell.ColumnSpan - 1, index + cell.RowSpan - 1));

                if (cell.ScalarType is not null)
                {
                    var scalar = CreateCell(cell.Column, index, (uint)cell.Style);
                    AddScalarValue(scalar, cell.ScalarType, cell.ScalarValue);
                    xml.Add(scalar);
                    continue;
                }

                var value = cell.Parameter is null
                    ? CellExportValue.InlineString(cell.Text)
                    : DocumentValue(values.GetValueOrDefault(cell.Parameter), template.NumberFormats[cell.Style]);

                xml.Add(BuildCellXml(new WorksheetCell(cell.Column, value, (uint)cell.Style), index));
            }

            await xml.WriteToAsync(writer, ct);
        }

        await writer.WriteEndElementAsync();

        if (merges.Count > 0)
        {
            await writer.WriteStartElementAsync(null, MergeCellsElement, NsSpreadsheet.NamespaceName);

            foreach (var merge in merges)
            {
                await MergeCell(merge).WriteToAsync(writer, ct);
            }

            await writer.WriteEndElementAsync();
        }

        await WritePageAsync(writer, template, ct);
        await writer.WriteEndElementAsync();
        await writer.WriteEndDocumentAsync();
        await writer.FlushAsync();
    }

    private static CellExportValue DocumentValue(JsonElement value, OutputNumberFormat format)
        => value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => CellExportValue.Blank(),
            JsonValueKind.Number => CellExportValue.Number(value.GetRawText()),
            JsonValueKind.True or JsonValueKind.False => CellExportValue.Boolean(value.GetBoolean()),
            JsonValueKind.String when format.IsDate && value.TryGetDateTime(out var date) => CellExportValue
                    .Number((date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date)
                    .ToOADate()
                    .ToString(CultureInfo.InvariantCulture)),
            _ => CellExportValue.InlineString(format.Display(value))
        };
}
