using System.Text.Json;
using System.Xml.Linq;
using NGB.Runtime.Output;
using Xunit;

namespace NGB.Runtime.Tests.Output;

public sealed class OutputNumberFormatTests
{
    [Theory]
    [InlineData(0, null, "1234.5")]
    [InlineData(49, null, "1234.5")]
    [InlineData(1, null, "1235")]
    [InlineData(2, null, "1234.50")]
    [InlineData(3, null, "1,235")]
    [InlineData(4, null, "1,234.50")]
    [InlineData(9, null, "123450%")]
    [InlineData(10, null, "123450.00%")]
    [InlineData(14, null, "5/18/03")]
    [InlineData(21, null, "12:00:00")]
    [InlineData(22, null, "5/18/03 12:00")]
    [InlineData(164, "yyyy-mm-dd", "1903-05-18")]
    [InlineData(164, "yyyy-mm-dd hh:mm", "1903-05-18 12:00")]
    [InlineData(164, "yyyy-mm-dd hh:mm:ss", "1903-05-18 12:00:00")]
    [InlineData(164, "hh:mm", "12:00")]
    [InlineData(164, "hh:mm:ss", "12:00:00")]
    [InlineData(164, "#,##0.000#", "1,234.500")]
    public void Displays_excel_numbers_with_the_registered_format(int id, string? code, string expected)
    {
        var format = Read(id, code);
        Assert.Equal(expected, format.Display(1234.5m));
        Assert.Equal(expected, format.Display(JsonSerializer.SerializeToElement(1234.5m)));
    }

    [Theory]
    [InlineData(222, null)]
    [InlineData(164, "dd-mmm-yyyy")]
    [InlineData(164, "0000000000000000000000000000000000000000000000")]
    public void Rejects_unknown_number_formats(int id, string? code)
    {
        Assert.Throws<InvalidDataException>(() => Read(id, code));
    }

    [Theory]
    [InlineData("null", "")]
    [InlineData("{\"display\":null}", "")]
    [InlineData("{\"display\":\"Müller & Co.\"}", "Müller & Co.")]
    [InlineData("\"=A1+B1\"", "=A1+B1")]
    [InlineData("true", "Yes")]
    [InlineData("false", "No")]
    public void Keeps_typed_values_and_lookup_labels_as_printable_text(string json, string expected)
    {
        var format = Read(0);
        Assert.Equal(expected, format.Display(JsonSerializer.Deserialize<JsonElement>(json)));
    }

    [Fact]
    public void Formats_an_instant_using_utc_and_preserves_plain_date_labels()
    {
        var format = Read(164, "yyyy-mm-dd hh:mm");
        Assert.Equal("2026-07-02 02:15", format.Display(JsonSerializer.SerializeToElement("2026-07-01T22:15:00-04:00")));
        Assert.Equal("2026-07-01 00:00", format.Display(JsonSerializer.SerializeToElement("2026-07-01")));
        Assert.Equal("2026-07-01 22:15", format.Display(JsonSerializer.SerializeToElement("2026-07-01T22:15:00")));
        Assert.Equal("Date pending", format.Display(JsonSerializer.SerializeToElement("Date pending")));
        Assert.Equal("", format.Display(default(JsonElement)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("1e50")]
    public void Refuses_values_without_a_scalar_representation(string json)
    {
        var format = Read(0);
        Assert.Throws<InvalidDataException>(() => format.Display(JsonSerializer.Deserialize<JsonElement>(json)));
    }

    private static OutputNumberFormat Read(int id, string? code = null)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var formats = new XElement(ns + "cellXfs",
            new XElement(ns + "xf", id == 0 ? null : new XAttribute("numFmtId", id)));
        var custom = code is null ? null : new XElement(ns + "numFmts",
            new XElement(ns + "numFmt", new XAttribute("numFmtId", id), new XAttribute("formatCode", code)));
        var styles = new XElement(ns + "styleSheet", custom, formats);
        return Assert.Single(OutputNumberFormat.Read(styles));
    }
}
