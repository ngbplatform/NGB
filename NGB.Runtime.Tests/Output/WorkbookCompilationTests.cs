using System.Text;
using System.Xml.Linq;
using NGB.Definitions;
using NGB.Runtime.Output;
using NGB.Tools.Exceptions;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed class WorkbookCompilationTests
{
    [Fact]
    public void Resolves_named_areas_dimensions_shared_strings_merges_and_print_settings()
    {
        var book = new WorkbookFixture();
        book.Workbook.Element(Sheet + "definedNames")!.Add(Name("Footer", "A2:B2"),
            Name("_xlnm.Print_Titles", "A1:B1"), Name("_xlnm.Print_Area", "A1:B2"));
        book.Links.Add(Link("strings", "sharedStrings", "strings.xml"));
        book.ExtraParts.Add("xl/strings.xml", Encoding.UTF8.GetBytes(new XElement(Sheet + "sst",
            new XElement(Sheet + "si", new XElement(Sheet + "t", "Signed by Zoë"))).ToString()));
        book.Worksheet.Element(Sheet + "sheetData")!.Add(new XElement(Sheet + "row",
            new XAttribute("r", 2), new XAttribute("ht", 32),
            new XElement(Sheet + "c", new XAttribute("r", "A2"), new XAttribute("t", "s"), new XElement(Sheet + "v", 0))));
        book.Worksheet.Add(new XElement(Sheet + "mergeCells", new XElement(Sheet + "mergeCell", new XAttribute("ref", "A2:B2"))),
            new XElement(Sheet + "cols", new XElement(Sheet + "col", new XAttribute("min", 1),
                new XAttribute("max", 2), new XAttribute("width", 28))),
            new XElement(Sheet + "pageSetup", new XAttribute("orientation", "landscape"), new XAttribute("paperSize", 9)),
            new XElement(Sheet + "pageMargins", new XAttribute("left", .75)));

        var template = book.Compile();

        Assert.Equal([28d, 28d], template.Widths);
        Assert.Equal("A4", template.Page.Paper);
        Assert.Equal("landscape", template.Page.Orientation);
        Assert.Equal(.75, template.Page.Left);
        var head = Assert.Single(template.Areas[0].Rows);
        Assert.Equal("Catalog & orders", head.Cells[0].Text);
        Assert.Equal("45.25", head.Cells[1].ScalarValue);
        Assert.Equal("n", head.Cells[1].ScalarType);
        var footer = Assert.Single(template.Areas[1].Rows);
        Assert.Equal(32, footer.Height);
        var signature = Assert.Single(footer.Cells);
        Assert.Equal(2, signature.ColumnSpan);
        Assert.Equal("Signed by Zoë", signature.Text);
    }

    [Theory]
    [InlineData("A0")]
    [InlineData("A2:A1")]
    [InlineData("A1:B2:C3")]
    [InlineData("B1:C1")]
    [InlineData("A1:A4097")]
    [InlineData("A1:ZZZ1")]
    public void Rejects_unrenderable_named_areas(string range)
    {
        var book = new WorkbookFixture();
        book.Workbook.Descendants(Sheet + "definedName").Single().ReplaceWith(Name("Header", range));
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("formula")]
    [InlineData("hidden-column")]
    [InlineData("missing-column-index")]
    [InlineData("hidden-sheet-date-system")]
    [InlineData("area-overlap")]
    [InlineData("outside-merge")]
    [InlineData("overlapping-merges")]
    [InlineData("wrong-sheet")]
    [InlineData("rich-text")]
    [InlineData("incomplete-binding")]
    [InlineData("unknown-cell-type")]
    [InlineData("unknown-style")]
    [InlineData("local-name")]
    [InlineData("missing-header")]
    public void Refuses_workbooks_whose_rendering_would_change_the_authored_content(string scenario)
    {
        var book = new WorkbookFixture();
        var name = book.Workbook.Descendants(Sheet + "definedName").Single();
        var first = book.Worksheet.Descendants(Sheet + "c").First();
        switch (scenario)
        {
            case "formula":
                first.Add(new XElement(Sheet + "f", "SUM(1, 1)"));
                break;
            case "hidden-column":
                book.Worksheet.Add(new XElement(Sheet + "col", new XAttribute("min", 1),
                    new XAttribute("max", 1), new XAttribute("hidden", true)));
                break;
            case "missing-column-index":
                book.Worksheet.Add(new XElement(Sheet + "col"));
                break;
            case "hidden-sheet-date-system":
                book.Workbook.Add(new XElement(Sheet + "workbookPr", new XAttribute("date1904", true)));
                break;
            case "area-overlap":
                name.AddAfterSelf(Name("Footer", "A1:C2"));
                break;
            case "outside-merge":
                book.Worksheet.Add(new XElement(Sheet + "mergeCell", new XAttribute("ref", "A1:B2")));
                break;
            case "overlapping-merges":
                book.Worksheet.Add(Enumerable.Range(0, 2).Select(_ => new XElement(Sheet + "mergeCell", new XAttribute("ref", "A1:B1"))));
                break;
            case "wrong-sheet":
                name.Value = "Other!A1";
                break;
            case "rich-text":
                first.Element(Sheet + "is")!.Add(new XElement(Sheet + "r", "Styled text"));
                break;
            case "incomplete-binding":
                first.Descendants(Sheet + "t").Single().Value = "Order {{Number}}";
                break;
            case "unknown-cell-type":
                first.SetAttributeValue("t", "e");
                break;
            case "unknown-style":
                first.SetAttributeValue("s", 2);
                break;
            case "local-name":
                name.SetAttributeValue("localSheetId", 0);
                break;
            case "missing-header":
                name.Remove();
                break;
        }

        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("https://example.invalid")]
    [InlineData("//share/")]
    [InlineData(@"pages\\output.xml")]
    [InlineData("pages%20extra/output.xml")]
    [InlineData("pages/./output.xml")]
    [InlineData("pages//output.xml")]
    [InlineData("../../missing")]
    [InlineData("")]
    [InlineData("missing.xml")]
    public void Workbook_relationships_require_a_resolvable_internal_part(string target)
    {
        var book = new WorkbookFixture();
        book.Links.Elements().First().SetAttributeValue("Target", target);
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("portrait", "1", "Letter")]
    [InlineData("landscape", "9", "A4")]
    public void Accepts_the_supported_print_media(string orientation, string paper, string expectedPaper)
    {
        var book = new WorkbookFixture();
        book.Worksheet.Add(new XElement(Sheet + "pageSetup", new XAttribute("orientation", orientation),
            new XAttribute("paperSize", paper)));
        Assert.Equal(expectedPaper, book.Compile().Page.Paper);
    }

    [Fact]
    public void Reserved_resource_names_are_assembly_scoped_and_missing_templates_fail_configuration()
    {
        var builder = new DefinitionsBuilder();
        builder.AddOutputTemplate<WorkbookCompilationTests>(OutputTemplateKind.ReportExport, "example.summary", "reports.missing.xlsx");
        var duplicate = Assert.Throws<NgbConfigurationViolationException>(() =>
            builder.AddOutputTemplate<WorkbookFixture>(OutputTemplateKind.ReportExport, "EXAMPLE.SUMMARY", "another.xlsx"));
        Assert.Contains("Duplicate", duplicate.Message);
        var missing = Assert.Throws<NgbConfigurationViolationException>(() => new OutputTemplateRegistry(builder.Build()));
        Assert.Contains("example.summary", missing.Message);
        Assert.Contains("reports.missing.xlsx", missing.Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddOutputTemplate<WorkbookFixture>((OutputTemplateKind)99, "x", "x.xlsx"));
        Assert.Null(new OutputTemplateRegistry(new DefinitionsBuilder().Build()).Find(OutputTemplateKind.DocumentPrint, "example.invoice"));
    }
}
