using System.IO.Compression;
using System.Text;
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
        => WriteXlsxAsync(output, template, rows, 1_048_576, ct);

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
            titles.Add(title[..Math.Min(title.Length, 31 - suffix.Length)] + suffix);

            await using var entry = await archive.CreateEntry($"xl/worksheets/sheet{sheetNumber}.xml", CompressionLevel.Fastest).OpenAsync(ct);
            await using var writer = XmlWriter.Create(entry, new XmlWriterSettings { Async = true, Encoding = new UTF8Encoding(false), CloseOutput = false });
            await writer.WriteStartDocumentAsync();
            await writer.WriteStartElementAsync(null, "worksheet", NsSpreadsheet.NamespaceName);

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
            await using var mergeWriter = new StreamWriter(mergeFile, new UTF8Encoding(false), leaveOpen: true);

            var occupied = new HashSet<string>();
            var worksheet = new WorksheetExport([], merges, template.Columns.Count, headerCount, CountFrozenColumns(template.Columns));

            await BuildSheetViews(worksheet).WriteToAsync(writer, ct);
            await BuildColumnsXml(template.Columns.Count, format?.Template.Widths).WriteToAsync(writer, ct);
            await writer.WriteStartElementAsync(null, "sheetData", NsSpreadsheet.NamespaceName);

            var index = 1;

            if (format is not null)
            {
                foreach (var heading in format.Heading)
                {
                    var xml = new XElement(NsSpreadsheet + "row", new XAttribute("r", index),
                        new XAttribute("ht", heading.Height), new XAttribute("customHeight", 1));

                    foreach (var cell in heading.Cells.Where(c => c.Column <= template.Columns.Count))
                    {
                        var value = cell.Parameter switch
                        {
                            "Title" => template.Meta?.Title,
                            "Subtitle" => template.Meta?.Subtitle,
                            _ => cell.Text
                        };

                        var fullWidth = cell.Column == 1 && cell.ColumnSpan == format.Template.Widths.Length;
                        var end = fullWidth
                            ? template.Columns.Count
                            : Math.Min(template.Columns.Count, cell.Column + cell.ColumnSpan - 1);

                        if (end > cell.Column || cell.RowSpan > 1)
                            merges.Add($"{GetCellReference(cell.Column, index)}:{GetCellReference(end, index + cell.RowSpan - 1)}");

                        if (cell.ScalarType is not null)
                        {
                            xml.Add(new XElement(NsSpreadsheet + "c",
                                new XAttribute("r", GetCellReference(cell.Column, index)),
                                new XAttribute("s", cell.Style),
                                new XAttribute("t", cell.ScalarType),
                                new XElement(NsSpreadsheet + "v", cell.ScalarValue)));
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
                await writer.WriteStartElementAsync(null, "mergeCells", NsSpreadsheet.NamespaceName);

                while (await mergeReader.ReadLineAsync(ct) is { } merge)
                {
                    await new XElement(NsSpreadsheet + "mergeCell", new XAttribute("ref", merge)).WriteToAsync(writer, ct);
                }

                await writer.WriteEndElementAsync();
            }

            if (format is not null)
            {
                var page = format.Template.Page;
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
                        new XAttribute("paperSize", page.Paper == "A4" ? 9 : 1))
                    .WriteToAsync(writer, ct);
                
                if (format.Template.Image is not null)
                    await new XElement(NsSpreadsheet + "drawing", new XAttribute(NsRel + "id", "rId1")).WriteToAsync(writer, ct);
            }
            await writer.WriteEndElementAsync();
            await writer.WriteEndDocumentAsync();
            await writer.FlushAsync();

            Task WriteRowAsync(ReportSheetRowDto row)
            {
                var xml = BuildRowXml(BuildWorksheetRow(row, index++, template.Columns.Count, merges, occupied, format));
                if (format is not null)
                {
                    xml.SetAttributeValue("ht", format.Height(row.RowKind));
                    xml.SetAttributeValue("customHeight", 1);
                }

                return xml.WriteToAsync(writer, ct);
            }
        } while (hasRow);

        var workbook = XDocument.Parse(BuildWorkbookXml(titles[0]));
        workbook.Root!.Element(NsSpreadsheet + "sheets")!.ReplaceNodes(titles.Select((t, i)
            => new XElement(NsSpreadsheet + "sheet",
                new XAttribute("name", t),
                new XAttribute("sheetId", i + 1),
                new XAttribute(NsRel + "id", $"rId{i + 1}"))));

        var relationships = XDocument.Parse(BuildWorkbookRelationshipsXml());
        relationships.Root!.ReplaceNodes(titles.Select((_, i)
            => new XElement(NsPackageRel + "Relationship",
                new XAttribute("Id", $"rId{i + 1}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i + 1}.xml"))));
        relationships.Root.Add(
            new XElement(NsPackageRel + "Relationship",
            new XAttribute("Id", $"rId{titles.Count + 1}"),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
            new XAttribute("Target", "styles.xml")));

        var contentTypes = XDocument.Parse(BuildContentTypesXml());
        for (var i = 2; i <= titles.Count; i++)
        {
            contentTypes.Root!.Add(
                new XElement(NsContentTypes + "Override",
                    new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }

        if (format is not null)
        {
            var names = new XElement(NsSpreadsheet + "definedNames");
            for (var i = 0; i < titles.Count; i++)
            {
                var prefix = "'" + titles[i].Replace("'", "''") + "'!";
                names.Add(new XElement(NsSpreadsheet + "definedName",
                    new XAttribute("name", "_xlnm.Print_Titles"),
                    new XAttribute("localSheetId", i), prefix + "$1:$" + headerCount));
            }

            workbook.Root.Add(names);

            if (format.Template.Image is { } logo)
                await WriteImageAsync(archive, contentTypes.Root!, titles.Count, logo, ct);
        }

        await WriteEntryAsync(archive, "[Content_Types].xml", ToXmlString(contentTypes), ct);
        await WriteEntryAsync(archive, "_rels/.rels", BuildRootRelationshipsXml(), ct);
        await WriteEntryAsync(archive, "docProps/core.xml", BuildCoreXml(template.Meta?.Title ?? title), ct);
        await WriteEntryAsync(archive, "xl/workbook.xml", ToXmlString(workbook), ct);
        await WriteEntryAsync(archive, "xl/_rels/workbook.xml.rels", ToXmlString(relationships), ct);
        await WriteEntryAsync(archive, "xl/styles.xml", format?.StyleSheet.ToString(SaveOptions.DisableFormatting) ?? BuildStylesXml(), ct);
        
        var app = XDocument.Parse(BuildAppXml(title));
        var vt = XNamespace.Get("http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes");
        app.Descendants(vt + "i4").Single().Value = titles.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var titleVector = app.Root!.Element(NsExtended + "TitlesOfParts")!.Element(vt + "vector")!;
        titleVector.SetAttributeValue("size", titles.Count);
        titleVector.ReplaceNodes(titles.Select(t => new XElement(vt + "lpstr", t)));

        await WriteEntryAsync(archive, "docProps/app.xml", ToXmlString(app), ct);
    }

    private static async Task WriteImageAsync(
        ZipArchive archive,
        XElement contentTypes,
        int sheets,
        OutputTemplateImage logo,
        CancellationToken ct)
    {
        contentTypes.Add(new XElement(NsContentTypes + "Default",
            new XAttribute("Extension", "png"),
            new XAttribute("ContentType", "image/png")));

        await using (var file = await archive.CreateEntry("xl/media/logo.png").OpenAsync(ct))
            await file.WriteAsync(logo.Bytes, ct);

        for (var i = 1; i <= sheets; i++)
        {
            var drawing = $"drawing{i}.xml";
            contentTypes.Add(new XElement(NsContentTypes + "Override",
                new XAttribute("PartName", "/xl/drawings/" + drawing),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.drawing+xml")));

            await WriteEntryAsync(archive, $"xl/worksheets/_rels/sheet{i}.xml.rels", Relationship("drawing", "../drawings/" + drawing), ct);
            await WriteEntryAsync(archive, "xl/drawings/" + drawing, logo.BuildDrawing().ToString(SaveOptions.DisableFormatting), ct);
            await WriteEntryAsync(archive, "xl/drawings/_rels/" + drawing + ".rels", Relationship("image", "../media/logo.png"), ct);
        }

        static string Relationship(string type, string target)
            => new XElement(NsPackageRel + "Relationships",
                new XElement(NsPackageRel + "Relationship",
                new XAttribute("Id", "rId1"),
                new XAttribute("Type", NsRel.NamespaceName + "/" + type),
                new XAttribute("Target", target)))
                .ToString(SaveOptions.DisableFormatting);
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string path, string content, CancellationToken ct)
    {
        await using var entry = await archive.CreateEntry(path, CompressionLevel.Fastest).OpenAsync(ct);
        await using var writer = new StreamWriter(entry, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(content.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }
}
