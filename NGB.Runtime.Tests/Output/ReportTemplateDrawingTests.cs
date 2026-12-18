using System.Xml.Linq;
using NGB.Contracts.Reporting;
using NGB.Definitions;
using NGB.Runtime.Reporting;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed partial class ReportTemplateWorkbookTests
{
    [Theory]
    [InlineData("worksheet link")]
    [InlineData("drawing type")]
    [InlineData("anchor type")]
    [InlineData("missing from")]
    [InlineData("missing ext")]
    [InlineData("vertical offset")]
    [InlineData("missing pic")]
    [InlineData("missing blipFill")]
    [InlineData("missing blip")]
    [InlineData("missing embed")]
    [InlineData("unsupported anchor child")]
    [InlineData("foreign anchor child")]
    [InlineData("long description")]
    [InlineData("large row")]
    [InlineData("missing width")]
    [InlineData("oversized height")]
    [InlineData("heading starts below first row")]
    [InlineData("report logo in second column")]
    [InlineData("image on merged continuation")]
    [InlineData("occupied cell")]
    [InlineData("short row")]
    public void Requires_a_repeatable_embedded_picture_in_a_visible_header_cell(string condition)
    {
        var book = Report();
        var drawing = AddLogo(book);
        var anchor = drawing.Elements().Single();
        var origin = anchor.Elements().First();
        var extent = anchor.Elements().ElementAt(1);
        switch (condition)
        {
            case "worksheet link":
                book.Worksheet.Element(Sheet + "drawing")!.RemoveAttributes();
                break;
            case "drawing type":
                drawing.Name = "drawing";
                break;
            case "anchor type":
                anchor.Name = anchor.Name.Namespace + "twoCellAnchor";
                break;
            case "vertical offset":
                origin.Element(origin.Name.Namespace + "rowOff")!.Value = "2";
                break;
            case "missing embed":
                drawing.Descendants().Single(element => element.Name.LocalName == "blip").Attribute(Office + "embed")!.Remove();
                break;
            case "unsupported anchor child":
                anchor.Add(new XElement(anchor.Name.Namespace + "shape"));
                break;
            case "foreign anchor child":
                anchor.Add(new XElement("graphic"));
                break;
            case "long description":
                drawing.Descendants().Single(x => x.Name.LocalName == "cNvPr").SetAttributeValue("descr", new string('x', 257));
                break;
            case "large row":
                origin.Element(origin.Name.Namespace + "row")!.Value = "4096";
                break;
            case "missing width":
                extent.Attribute("cx")!.Remove();
                break;
            case "oversized height":
                extent.SetAttributeValue("cy", 20_000_000);
                break;
            case "heading starts below first row":
                book.Workbook.Descendants(Sheet + "definedName").First().ReplaceWith(Name("Header", "A2:B2"));
                break;
            case "report logo in second column":
                origin.Element(origin.Name.Namespace + "col")!.Value = "1";
                break;
            case "image on merged continuation":
                origin.Element(origin.Name.Namespace + "row")!.Value = "1";
                book.Worksheet.Add(new XElement(Sheet + "mergeCell", new XAttribute("ref", "A1:A2")));
                break;
            case "occupied cell":
                book.Worksheet.Descendants(Sheet + "c").First().Add(new XElement(Sheet + "v", 42));
                break;
            case "short row":
                book.Worksheet.Descendants(Sheet + "row").First().SetAttributeValue("ht", 0);
                break;
            default:
                drawing.Descendants().Single(node => node.Name.LocalName == condition["missing ".Length..]).Remove();
                break;
        }

        book.ExtraParts["xl/drawings/brand.xml"] = Xml(drawing);
        Assert.Throws<InvalidDataException>(() => book.Compile(OutputTemplateKind.ReportExport));
    }

    [Theory]
    [InlineData("B1", 1, 0)]
    [InlineData("IV1", 255, 0)]
    [InlineData("A4096", 0, 4095)]
    public void A_document_logo_can_start_in_the_last_cell_of_the_header(string lastCell, int column, int row)
    {
        var book = Report();
        var drawing = AddLogo(book);
        var origin = drawing.Descendants().Single(node => node.Name.LocalName == "from");
        origin.SetElementValue(origin.Name.Namespace + "col", column);
        origin.SetElementValue(origin.Name.Namespace + "row", row);
        book.Workbook.Element(Sheet + "definedNames")!.ReplaceNodes(Name("Header", $"A1:{lastCell}"));
        book.Worksheet.Element(Sheet + "sheetData")!.RemoveNodes();
        book.ExtraParts["xl/drawings/brand.xml"] = Xml(drawing);

        var template = book.Compile(OutputTemplateKind.DocumentPrint);
        var cell = template.Areas.Single().Rows[row].Cells[column];
        Assert.Equal(column + 1, cell.Column);
        Assert.Equal("Brand mark", cell.Image!.Description);
    }

    [Theory]
    [InlineData("col", 256)]
    [InlineData("row", 4096)]
    public void Rejects_an_image_origin_past_the_template_axis_limit(string axis, int position)
    {
        var book = Report();
        var drawing = AddLogo(book);
        var origin = drawing.Descendants().Single(node => node.Name.LocalName == "from");
        origin.SetElementValue(origin.Name.Namespace + axis, position);
        book.ExtraParts["xl/drawings/brand.xml"] = Xml(drawing);

        var error = Assert.Throws<InvalidDataException>(() => book.Compile());
        Assert.Equal("Invalid image origin.", error.Message);
    }

    [Theory]
    [InlineData("nvPicPr")]
    [InlineData("cNvPr")]
    public void Missing_optional_image_description_defaults_to_empty(string element)
    {
        var book = Report();
        var drawing = AddLogo(book);
        drawing.Descendants().Single(node => node.Name.LocalName == element).Remove();
        book.ExtraParts["xl/drawings/brand.xml"] = Xml(drawing);
        Assert.Empty(book.Compile(OutputTemplateKind.ReportExport).Image!.Print.Description);
    }

    [Theory]
    [InlineData("datetime", 22)]
    [InlineData("datetimeoffset", 22)]
    [InlineData("time", 21)]
    public void Date_or_time_column_style_retains_the_band_and_reuses_the_derived_format(string type, int expected)
    {
        var book = Report();
        var format = new ReportTemplateFormat(book.Compile(OutputTemplateKind.ReportExport));
        var id = format.Style(ReportRowKind.Detail, type);
        Assert.Equal(id, format.Style(ReportRowKind.Detail, type));
        var style = format.StyleSheet.Element(Sheet + "cellXfs")!.Elements().ElementAt((int)id);
        Assert.Equal(expected, (int?)style.Attribute("numFmtId"));

        book.Styles.Descendants(Sheet + "xf").Single().SetAttributeValue("numFmtId", 14);
        var authored = new ReportTemplateFormat(book.Compile(OutputTemplateKind.ReportExport));
        Assert.Equal(0u, authored.Style(ReportRowKind.Detail, type));
    }
}
