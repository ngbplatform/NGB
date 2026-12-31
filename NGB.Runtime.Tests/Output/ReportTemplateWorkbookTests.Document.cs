using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using NGB.Runtime.Output;
using NGB.Runtime.Reporting;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed partial class ReportTemplateWorkbookTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Document_preserves_logo_scalar_cells_and_both_merge_directions(bool merged)
    {
        var fixture = Report();
        AddLogo(fixture);
        var template = fixture.Compile(NGB.Definitions.OutputTemplateKind.ReportExport);
        var row = new TemplateRow(15, [
            new(1, 0, "Heading", null, merged ? 2 : 1, 1),
            new(3, 0, "", null, 1, merged ? 2 : 1) { ScalarType = "b", ScalarValue = "1" }
        ]);
        using var output = new MemoryStream();
        await new ReportXlsxExportService().WriteDocumentAsync(output, template,
            [new(row, new Dictionary<string, JsonElement>())], "Test", default);

        using var book = new ZipArchive(output);
        Assert.Equal(Logo.Length, book.GetEntry("xl/media/logo.png")!.Length);
        using var stream = book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XElement.Load(stream);
        Assert.Equal("1", sheet.Descendants(Sheet + "v").Single().Value);
        Assert.Equal(merged ? new[] { "A1:B1", "C1:C2" } : [],
            sheet.Descendants(Sheet + "mergeCell").Select(x => x.Attribute("ref")!.Value));
    }

    [Fact]
    public async Task Document_serializes_different_parameter_types_and_normalizes_offset_dates()
    {
        var fixture = new WorkbookFixture();
        fixture.Styles.Element(Sheet + "cellXfs")!.Add(new XElement(Sheet + "xf", new XAttribute("numFmtId", 14)));
        var values = new object?[] { null, 12, true, false, "literal", "2025-01-02", "2025-01-02T03:00:00+03:00", "invalid", new { display = "Party" } };
        var rows = values.Select((value, i) => new DocumentWorkbookRow(
            new TemplateRow(15, [new(1, i is >= 5 and <= 7 ? 1 : 0, "", "value", 1, 1)]),
            new Dictionary<string, JsonElement> { ["value"] = JsonSerializer.SerializeToElement(value) })).ToArray();
        using var output = new MemoryStream();
        await new ReportXlsxExportService().WriteDocumentAsync(output, fixture.Compile(), rows, "Test", default);

        using var book = new ZipArchive(output);
        using var stream = book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var cells = XElement.Load(stream).Descendants(Sheet + "c").ToArray();
        var day = new DateTime(2025, 1, 2).ToOADate().ToString(CultureInfo.InvariantCulture);
        Assert.Equal(["", "12", "1", "0", "literal", day, day, "invalid", "Party"], cells.Select(x => x.Value));
    }
}
