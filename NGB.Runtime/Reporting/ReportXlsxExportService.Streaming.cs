using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using NGB.Contracts.Reporting;
using NGB.Runtime.Output;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Reporting;

public sealed partial class ReportXlsxExportService
{
    public Task WriteXlsxAsync(
        Stream output,
        ReportSheetDto template,
        IAsyncEnumerable<ReportSheetRowDto> rows,
        CancellationToken ct)
        => WriteXlsxAsync(output, template, rows, XlsxFormat.MaxWorksheetRows, ct);

    internal async Task WriteXlsxAsync(
        Stream output,
        ReportSheetDto template,
        IAsyncEnumerable<ReportSheetRowDto> rows,
        int rowsPerWorksheet,
        CancellationToken ct,
        ReportTemplateFormat? format = null)
    {
        var headers = template.HeaderRows?.Count > 0
            ? template.HeaderRows
            : [BuildFlatHeaderRow(template.Columns)];

        var headerCount = headers.Count + (format?.Heading.Count ?? 0);
        if (rowsPerWorksheet <= headerCount)
            throw new ArgumentOutOfRangeException(nameof(rowsPerWorksheet));

        await using var bufferedOutput = new AsyncExportBuffer(output, ct);
        await using var archive = await ZipArchive.CreateAsync(bufferedOutput, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        var titles = new List<string>();
        var title = SanitizeWorksheetTitle(template.Meta?.Title);
        await using var enumerator = rows.GetAsyncEnumerator(ct);
        var hasRow = await enumerator.MoveNextAsync();

        do
        {
            ct.ThrowIfCancellationRequested();

            var sheetNumber = titles.Count + 1;
            var suffix = sheetNumber == 1 ? "" : $" ({sheetNumber})";
            titles.Add(title[..Math.Min(title.Length, XlsxFormat.MaxWorksheetNameLength - suffix.Length)] + suffix);

            await using var entry = await archive.CreateEntry(WorksheetPath(sheetNumber), CompressionLevel.Fastest).OpenAsync(ct);
            await using var writer = XmlWriter.Create(entry, new XmlWriterSettings { Async = true, Encoding = Utf8, CloseOutput = false });
            await writer.WriteStartDocumentAsync();
            await writer.WriteStartElementAsync(null, WorksheetElement, NsSpreadsheet.NamespaceName);

            var merges = new List<string>();

            var mergeOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose
            };

            if (!OperatingSystem.IsWindows())
                mergeOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            await using var mergeFile = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), mergeOptions);
            await using var mergeWriter = new StreamWriter(mergeFile, Utf8, leaveOpen: true);

            var occupied = new HashSet<string>();
            var worksheet = new WorksheetExport([], merges, template.Columns.Count, headerCount, CountFrozenColumns(template.Columns));

            await BuildSheetViews(worksheet).WriteToAsync(writer, ct);
            await BuildColumnsXml(template.Columns.Count, format?.Template.Widths).WriteToAsync(writer, ct);
            await writer.WriteStartElementAsync(null, SheetDataElement, NsSpreadsheet.NamespaceName);

            var index = 1;

            if (format is not null)
            {
                foreach (var heading in format.Heading)
                {
                    var xml = CreateRow(index);
                    SetRowHeight(xml, heading.Height);

                    foreach (var cell in heading.Cells.Where(c => c.Column <= template.Columns.Count))
                    {
                        var value = cell.Parameter switch
                        {
                            OutputTemplateSyntax.Title => template.Meta?.Title,
                            OutputTemplateSyntax.Subtitle => template.Meta?.Subtitle,
                            _ => cell.Text
                        };

                        var fullWidth = cell.Column == 1 && cell.ColumnSpan == format.Template.Widths.Length;
                        var end = fullWidth
                            ? template.Columns.Count
                            : Math.Min(template.Columns.Count, cell.Column + cell.ColumnSpan - 1);

                        if (end > cell.Column || cell.RowSpan > 1)
                            merges.Add(GetRangeReference(cell.Column, index, end, index + cell.RowSpan - 1));

                        if (cell.ScalarType is not null)
                        {
                            var scalar = CreateCell(cell.Column, index, (uint)cell.Style);
                            AddScalarValue(scalar, cell.ScalarType, cell.ScalarValue);
                            xml.Add(scalar);
                        }
                        else
                        {
                            xml.Add(BuildCellXml(new(cell.Column, CellExportValue.InlineString(value ?? ""), (uint)cell.Style), index));
                        }
                    }

                    await xml.WriteToAsync(writer, ct);
                    index++;
                }
            }

            foreach (var header in headers)
            {
                await WriteRowAsync(header);
            }

            foreach (var merge in merges)
            {
                await mergeWriter.WriteLineAsync(merge.AsMemory(), ct);
            }

            merges.Clear();
            occupied.Clear();

            while (hasRow && index <= rowsPerWorksheet)
            {
                ct.ThrowIfCancellationRequested();

                var row = enumerator.Current;
                if (row.Cells.Any(c => c.RowSpan > 1))
                    throw new NgbInvariantViolationException("Report data rows must not span multiple rows.");

                await WriteRowAsync(row);
                foreach (var merge in merges)
                {
                    await mergeWriter.WriteLineAsync(merge.AsMemory(), ct);
                }

                merges.Clear();
                occupied.Clear();

                hasRow = await enumerator.MoveNextAsync();
            }

            await writer.WriteEndElementAsync();
            await mergeWriter.FlushAsync(ct);

            if (mergeFile.Length > 0)
            {
                mergeFile.Position = 0;
                using var mergeReader = new StreamReader(mergeFile, leaveOpen: true);
                await writer.WriteStartElementAsync(null, MergeCellsElement, NsSpreadsheet.NamespaceName);

                while (await mergeReader.ReadLineAsync(ct) is { } merge)
                {
                    await MergeCell(merge).WriteToAsync(writer, ct);
                }

                await writer.WriteEndElementAsync();
            }

            if (format is not null)
                await WritePageAsync(writer, format.Template, ct);

            await writer.WriteEndElementAsync();
            await writer.WriteEndDocumentAsync();
            await writer.FlushAsync();

            Task WriteRowAsync(ReportSheetRowDto row)
            {
                var xml = BuildRowXml(BuildWorksheetRow(
                    row, 
                    index++,
                    template.Columns.Count,
                    merges,
                    occupied,
                    format));

                if (format is not null)
                    SetRowHeight(xml, format.Height(row.RowKind));

                return xml.WriteToAsync(writer, ct);
            }
        } while (hasRow);

        if (format?.Template.Image is { } logo)
        {
            await using var entry = await archive.CreateEntry(LogoPath).OpenAsync(ct);
            await entry.WriteAsync(logo.Bytes, ct);
        }

        foreach (var (path, content) in BuildWorkbookParts(titles, template.Meta?.Title ?? title, format, headerCount))
        {
            await WriteEntryAsync(archive, path, content, ct);
        }
    }

    private static async Task WritePageAsync(XmlWriter writer, OutputTemplate template, CancellationToken ct)
    {
        var page = template.Page;
        await new XElement(NsSpreadsheet + "pageMargins",
                new XAttribute("top", page.Top),
                new XAttribute("left", page.Left),
                new XAttribute("bottom", page.Bottom),
                new XAttribute("right", page.Right),
                new XAttribute("header", 0),
                new XAttribute("footer", 0))
            .WriteToAsync(writer, ct);

        await new XElement(NsSpreadsheet + "pageSetup",
                new XAttribute("orientation", page.Orientation),
                new XAttribute("paperSize", page.Paper == "A4" ? XlsxFormat.A4PaperCode : XlsxFormat.LetterPaperCode))
            .WriteToAsync(writer, ct);

        if (template.Image is not null)
        {
            var drawing = new XElement(
                NsSpreadsheet + XlsxFormat.DrawingRelationship,
                new XAttribute(XlsxFormat.OfficeRelationships + "id", XlsxFormat.FirstRelationshipId));

            await drawing.WriteToAsync(writer, ct);
        }
    }

    private static void SetRowHeight(XElement row, double height)
    {
        row.SetAttributeValue("ht", height);
        row.SetAttributeValue("customHeight", 1);
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string path, string content, CancellationToken ct)
    {
        await using var entry = await archive.CreateEntry(path, CompressionLevel.Fastest).OpenAsync(ct);
        await using var writer = new StreamWriter(entry, Utf8, leaveOpen: true);
        await writer.WriteAsync(content.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }
}
