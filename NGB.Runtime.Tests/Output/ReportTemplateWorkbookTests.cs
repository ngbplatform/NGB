using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NGB.Contracts.Reporting;
using NGB.Definitions;
using NGB.Runtime.Reporting;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed partial class ReportTemplateWorkbookTests
{
    private static readonly byte[] Logo = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==");

    [Fact]
    public async Task Each_sheet_repeats_the_static_logo_and_preserves_the_types_and_styles_of_its_cells()
    {
        var fixture = Report();
        AddLogo(fixture);
        var template = fixture.Compile(OutputTemplateKind.ReportExport);
        Assert.Equal("Brand mark", template.Image!.Print.Description);
        var format = new ReportTemplateFormat(template);
        var layout = new ReportSheetDto([new("date", "Ordered", "date"), new("paid", "Paid", "bool")], []);
        var writer = new ReportXlsxExportService();
        using var bytes = new MemoryStream();
        await writer.WriteXlsxAsync(bytes, layout, Rows(), 4, default, format);
        bytes.Position = 0;

        using var archive = new ZipArchive(bytes);
        using var image = archive.GetEntry("xl/media/logo.png")!.Open();
        using var stored = new MemoryStream();
        await image.CopyToAsync(stored);
        Assert.Equal(Logo, stored.ToArray());
        for (var number = 1; number <= 2; number++)
        {
            var worksheet = Read($"xl/worksheets/sheet{number}.xml");
            var cells = worksheet.Descendants(Sheet + "c").ToDictionary(cell => cell.Attribute("r")!.Value);
            Assert.Equal("45.25", cells["B1"].Element(Sheet + "v")!.Value);
            Assert.Equal("n", (string?)cells["B1"].Attribute("t"));
            Assert.Equal("b", (string?)cells["A2"].Attribute("t"));
            Assert.Equal("1", cells["A2"].Value);
            Assert.Equal("d", (string?)cells["B2"].Attribute("t"));
            Assert.Equal("2026-04-05", cells["B2"].Value);
            Assert.NotNull(worksheet.Element(Sheet + "drawing"));
            var drawing = Read($"xl/drawings/drawing{number}.xml");
            Assert.Equal("Brand mark", drawing.Descendants().Single(element => element.Name.LocalName == "cNvPr").Attribute("descr")!.Value);
            Assert.Contains(Read($"xl/worksheets/_rels/sheet{number}.xml.rels").Elements(),
                link => (string?)link.Attribute("Target") == $"../drawings/drawing{number}.xml");
            Assert.Contains(Read($"xl/drawings/_rels/drawing{number}.xml.rels").Elements(),
                link => (string?)link.Attribute("Target") == "../media/logo.png");
        }

        var titles = Read("xl/workbook.xml").Descendants(Sheet + "definedName").ToArray();
        Assert.Equal(2, titles.Length);
        Assert.All(titles, title => Assert.EndsWith("!$1:$3", title.Value));
        Assert.Equal(2, Read("xl/styles.xml").Element(Sheet + "cellXfs")!.Elements().Count());

        XElement Read(string name)
        {
            using var entry = archive.GetEntry(name)!.Open();
            return XElement.Load(entry);
        }
    }

    [Theory]
    [InlineData("A1:B1", 3, "A1:C1")]
    [InlineData("A1:A2", 1, "A1:A2")]
    public async Task Static_header_merges_follow_the_selected_width_and_retain_vertical_extent(
        string sourceRange, int visibleColumns, string expectedRange)
    {
        var book = Report();
        book.Worksheet.Add(new XElement(Sheet + "mergeCell", new XAttribute("ref", sourceRange)));
        book.Worksheet.Add(new XElement(Sheet + "pageSetup", new XAttribute("paperSize", 9),
            new XAttribute("orientation", "landscape")));
        var format = new ReportTemplateFormat(book.Compile(OutputTemplateKind.ReportExport));
        var columns = Enumerable.Range(0, visibleColumns).Select(index =>
            new ReportSheetColumnDto($"c{index}", $"Column {index}", "string")).ToArray();
        using var stream = new MemoryStream();
        var writer = new ReportXlsxExportService();
        await writer.WriteXlsxAsync(stream, new(columns, []), AsyncEnumerable.Empty<ReportSheetRowDto>(), 10, default, format);
        stream.Position = 0;

        using var package = new ZipArchive(stream);
        using var input = package.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XElement.Load(input);
        Assert.Equal(expectedRange, (string?)sheet.Descendants(Sheet + "mergeCell").Single().Attribute("ref"));
        Assert.Equal("9", (string?)sheet.Element(Sheet + "pageSetup")!.Attribute("paperSize"));
        Assert.Equal("landscape", (string?)sheet.Element(Sheet + "pageSetup")!.Attribute("orientation"));
    }

    [Theory]
    [InlineData("image outside header", "row", "8")]
    [InlineData("horizontal offset", "colOff", "300")]
    [InlineData("missing row", "row", null)]
    [InlineData("negative column", "col", "-1")]
    public void Rejects_an_image_placement_that_cannot_be_repeated(string description, string element, string? value)
    {
        var fixture = Report();
        var drawing = AddLogo(fixture);
        var coordinate = drawing.Descendants().Single(node => node.Name.LocalName == element);
        if (value is null)
            coordinate.Remove();
        else
            coordinate.Value = value;

        fixture.ExtraParts["xl/drawings/brand.xml"] = Xml(drawing);
        var error = Assert.Throws<InvalidDataException>(() => fixture.Compile(OutputTemplateKind.ReportExport));
        Assert.False(string.IsNullOrWhiteSpace(error.Message), description);
    }

    [Theory]
    [InlineData("extra")]
    [InlineData("missing detail")]
    [InlineData("static detail")]
    [InlineData("unknown heading")]
    [InlineData("two band rows")]
    [InlineData("two band cells")]
    public void Refuses_an_incomplete_or_ambiguous_dynamic_report_layout(string error)
    {
        var fixture = Report();
        var names = fixture.Workbook.Element(Sheet + "definedNames")!;
        var detail = names.Elements().Single(n => (string?)n.Attribute("name") == "ReportDetail");
        switch (error)
        {
            case "extra":
                names.Add(Name("Notes", "A8"));
                break;
            case "missing detail":
                detail.Remove();
                break;
            case "two band rows":
                detail.ReplaceWith(Name("ReportDetail", "A8:A9"));
                break;
            case "two band cells":
                detail.ReplaceWith(Name("ReportDetail", "A5:B5"));
                break;
            case "static detail":
                fixture.Worksheet.Descendants(Sheet + "c").Single(c => (string?)c.Attribute("r") == "A5")
                    .Descendants(Sheet + "t").Single().Value = "Constant";
                break;
            case "unknown heading":
                fixture.Worksheet.Descendants(Sheet + "c").First().Add(new XAttribute("t", "inlineStr"),
                    new XElement(Sheet + "is", new XElement(Sheet + "t", "{{unknown}}")));
                break;
        }

        Assert.Throws<InvalidDataException>(() => fixture.Compile(OutputTemplateKind.ReportExport));
    }

    private static WorkbookFixture Report()
    {
        var book = new WorkbookFixture();
        var names = book.Workbook.Element(Sheet + "definedNames")!;
        names.Elements().Single().ReplaceWith(Name("Header", "A1:B2"));
        var data = book.Worksheet.Element(Sheet + "sheetData")!;
        var first = data.Descendants(Sheet + "c").First();
        first.RemoveNodes();
        first.Attribute("t")!.Remove();
        data.Add(new XElement(Sheet + "row", new XAttribute("r", 2),
            new XElement(Sheet + "c", new XAttribute("r", "A2"), new XAttribute("t", "b"), new XElement(Sheet + "v", 1)),
            new XElement(Sheet + "c", new XAttribute("r", "B2"), new XAttribute("t", "d"), new XElement(Sheet + "v", "2026-04-05"))));
        var row = 3;
        foreach (var band in new[] { "Header", "Group", "Detail", "Subtotal", "Total" })
        {
            names.Add(Name("Report" + band, $"A{row}"));
            data.Add(new XElement(Sheet + "row", new XAttribute("r", row),
                new XElement(Sheet + "c", new XAttribute("r", $"A{row}"), new XAttribute("t", "inlineStr"),
                    new XElement(Sheet + "is", new XElement(Sheet + "t", "{{value}}")))));
            row++;
        }

        return book;
    }

    private static XElement AddLogo(WorkbookFixture fixture)
    {
        XNamespace drawing = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        XNamespace art = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var root = new XElement(drawing + "wsDr", new XElement(drawing + "oneCellAnchor",
            new XElement(drawing + "from", new XElement(drawing + "col", 0), new XElement(drawing + "colOff", 0),
                new XElement(drawing + "row", 0), new XElement(drawing + "rowOff", 0)),
            new XElement(drawing + "ext", new XAttribute("cx", 9525), new XAttribute("cy", 9525)),
            new XElement(drawing + "pic", new XElement(drawing + "nvPicPr",
                new XElement(drawing + "cNvPr", new XAttribute("descr", "Brand mark"))),
                new XElement(drawing + "blipFill", new XElement(art + "blip", new XAttribute(Office + "embed", "picture")))),
            new XElement(drawing + "clientData")));
        fixture.Worksheet.Add(new XElement(Sheet + "drawing", new XAttribute(Office + "id", "graphic")));
        fixture.ExtraParts.Add("xl/pages/_rels/output.xml.rels",
            Xml(new XElement(Relationships + "Relationships", Link("graphic", "drawing", "../drawings/brand.xml"))));
        fixture.ExtraParts.Add("xl/drawings/brand.xml", Xml(root));
        fixture.ExtraParts.Add("xl/drawings/_rels/brand.xml.rels",
            Xml(new XElement(Relationships + "Relationships", Link("picture", "image", "../media/brand.png"))));
        fixture.ExtraParts.Add("xl/media/brand.png", Logo);
        return root;
    }

    private static byte[] Xml(XElement value) => Encoding.UTF8.GetBytes(value.ToString());

    private static async IAsyncEnumerable<ReportSheetRowDto> Rows()
    {
        foreach (var day in new[] { "2026-04-05", "2026-04-06" })
        {
            yield return new ReportSheetRowDto(ReportRowKind.Detail,
                [new(JsonSerializer.SerializeToElement(day), ValueType: "date"), new(JsonSerializer.SerializeToElement(true), ValueType: "bool")]);
            await Task.Yield();
        }
    }
}
