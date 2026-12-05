using System.Xml.Linq;
using NGB.Metadata.Base;
using NGB.Metadata.Documents.Hybrid;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed class WorkbookLayoutValidationTests
{
    [Theory]
    [InlineData("conditionalFormatting")]
    [InlineData("tableParts")]
    [InlineData("hyperlinks")]
    [InlineData("oleObjects")]
    public void Rejects_worksheet_content_that_cannot_be_rendered(string feature)
    {
        var book = new WorkbookFixture();
        book.Worksheet.Add(new XElement(Sheet + feature));
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("date system")]
    [InlineData("missing sheet")]
    [InlineData("missing sheet id")]
    [InlineData("missing rows")]
    [InlineData("missing row index")]
    [InlineData("hidden row")]
    [InlineData("missing areas")]
    [InlineData("unqualified area")]
    [InlineData("duplicate area")]
    [InlineData("too many areas")]
    [InlineData("too many cells")]
    [InlineData("too many merges")]
    public void Reports_incomplete_or_excessive_layouts(string condition)
    {
        var book = new WorkbookFixture();
        var names = book.Workbook.Element(Sheet + "definedNames")!;
        switch (condition)
        {
            case "date system":
                book.Workbook.Add(new XElement(Sheet + "workbookPr", new XAttribute("date1904", 1)));
                break;
            case "missing sheet":
                book.Workbook.Element(Sheet + "sheets")!.Remove();
                break;
            case "missing sheet id":
                book.Workbook.Descendants(Sheet + "sheet").Single().Attribute(Office + "id")!.Remove();
                break;
            case "missing rows":
                book.Worksheet.Element(Sheet + "sheetData")!.Remove();
                break;
            case "missing row index":
                book.Worksheet.Descendants(Sheet + "row").Single().Attribute("r")!.Remove();
                break;
            case "hidden row":
                book.Worksheet.Descendants(Sheet + "row").Single().SetAttributeValue("hidden", true);
                break;
            case "missing areas":
                names.Remove();
                break;
            case "unqualified area":
                names.Elements().Single().Value = "A1";
                break;
            case "duplicate area":
                names.Add(Name("header", "A2"));
                break;
            case "too many areas":
                names.Add(Enumerable.Range(2, 64).Select(row => Name($"Rows_part{row}", $"A{row}")));
                break;
            case "too many cells":
                names.Elements().Single().ReplaceWith(Name("Header", "A1:E4096"));
                break;
            case "too many merges":
                book.Worksheet.Add(Enumerable.Range(0, 257).Select(_ => new XElement(Sheet + "mergeCell", new XAttribute("ref", "A1:B1"))));
                break;
        }

        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData(1, null, 12, null)]
    [InlineData(0, 2, 12, null)]
    [InlineData(2, 1, 12, null)]
    [InlineData(1, 16385, 12, null)]
    [InlineData(1, 2, 0, null)]
    [InlineData(1, 2, 299, null)]
    [InlineData(1, 2, 12, "1")]
    public void Validates_column_bounds(int first, int? last, double width, string? hidden)
    {
        var book = new WorkbookFixture();
        var column = new XElement(Sheet + "col", new XAttribute("min", first), new XAttribute("width", width));
        column.SetAttributeValue("max", last);
        column.SetAttributeValue("hidden", hidden);
        book.Worksheet.Add(column);
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("paperSize", "42")]
    [InlineData("orientation", "sideways")]
    [InlineData("left", "-1")]
    [InlineData("right", "NaN")]
    [InlineData("bottom", "4")]
    public void Validates_page_settings(string setting, string value)
    {
        var book = new WorkbookFixture();
        var parent = setting is "paperSize" or "orientation" ? "pageSetup" : "pageMargins";
        book.Worksheet.Add(new XElement(Sheet + parent, new XAttribute(setting, value)));
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Fact]
    public void Rejects_a_negative_cell_style_index()
    {
        var book = new WorkbookFixture();
        book.Worksheet.Descendants(Sheet + "c").First().SetAttributeValue("s", -1);
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("b", "2")]
    [InlineData("d", "not a date")]
    [InlineData("inlineStr", "missing text")]
    [InlineData("str", "orphan}}")]
    public void Requires_well_formed_scalar_values(string type, string value)
    {
        var book = new WorkbookFixture();
        var cell = book.Worksheet.Descendants(Sheet + "c").First();
        cell.SetAttributeValue("t", type);
        cell.ReplaceNodes(new XElement(Sheet + "v", value));
        Assert.Throws<InvalidDataException>(() => book.Compile());
    }

    [Theory]
    [InlineData("Rows_missing", "Unknown table part")]
    [InlineData("Header_missing", "Unknown document area")]
    [InlineData("Signature", "Unknown document area")]
    [InlineData("Totals", "Unknown parameter")]
    public void Reports_the_unresolved_area_or_field_at_registration(string area, string reason)
    {
        var book = new WorkbookFixture();
        book.Workbook.Descendants(Sheet + "definedNames").Single().Add(Name(area, "A2"));
        book.Worksheet.Element(Sheet + "sheetData")!.Add(new XElement(Sheet + "row", new XAttribute("r", 2),
            new XElement(Sheet + "c", new XAttribute("r", "A2"), new XAttribute("t", "inlineStr"),
                new XElement(Sheet + "is", new XElement(Sheet + "t", "{{missing}}")))));
        var template = book.Compile();
        var metadata = new DocumentTypeMetadata("test", [new("test_order", TableKind.Head, [])]);
        var error = Assert.Throws<InvalidDataException>(() => template.ValidateDocument(metadata));
        Assert.Contains(reason, error.Message);
    }

    [Theory]
    [InlineData("Footer", "Sum.lines.qty", ColumnType.Decimal, false)]
    [InlineData("Totals", "Sum.other.qty", ColumnType.Decimal, false)]
    [InlineData("Totals", "Sum.lines.missing", ColumnType.Decimal, false)]
    [InlineData("Totals", "Sum.lines.qty", ColumnType.String, false)]
    [InlineData("Totals", "Sum.lines.qty", ColumnType.Decimal, true)]
    [InlineData("Totals", "Sum.lines.qty", ColumnType.Int32, true)]
    [InlineData("Totals", "Sum.lines.qty", ColumnType.Int64, true)]
    public void Totals_bind_only_registered_numeric_part_columns(string area, string binding, ColumnType type, bool valid)
    {
        var book = new WorkbookFixture();
        book.Workbook.Descendants(Sheet + "definedNames").Single().Add(Name(area, "A2"));
        book.Worksheet.Element(Sheet + "sheetData")!.Add(new XElement(Sheet + "row", new XAttribute("r", 2),
            new XElement(Sheet + "c", new XAttribute("r", "A2"), new XAttribute("t", "str"),
                new XElement(Sheet + "v", "{{" + binding + "}}"))));
        var template = book.Compile();
        var metadata = new DocumentTypeMetadata("test", [
            new("test_order", TableKind.Head, []),
            new("test_order_lines", TableKind.Part, [new("qty", type)], PartCode: "lines")
        ]);

        if (valid)
            template.ValidateDocument(metadata);
        else
            Assert.Contains("Invalid numeric total", Assert.Throws<InvalidDataException>(() => template.ValidateDocument(metadata)).Message);
    }

    [Fact]
    public void Vertically_merged_rows_and_disjoint_horizontal_merges_keep_their_extents()
    {
        var book = new WorkbookFixture();
        book.Workbook.Descendants(Sheet + "definedName").Single().ReplaceWith(Name("Header", "A1:D4"));
        foreach (var range in new[] { "A1:A2", "B1:C1", "A3:B3" })
            book.Worksheet.Add(new XElement(Sheet + "mergeCell", new XAttribute("ref", range)));

        var rows = book.Compile().Areas.Single().Rows;
        Assert.Equal(2, rows[0].Cells[0].RowSpan);
        Assert.Equal(2, rows[0].Cells[1].ColumnSpan);
        Assert.DoesNotContain(rows[1].Cells, cell => cell.Column == 1);
        Assert.Equal(2, rows[2].Cells[0].ColumnSpan);
    }
}
