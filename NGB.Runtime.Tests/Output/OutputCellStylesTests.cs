using System.Xml.Linq;
using NGB.Runtime.Output;
using Xunit;
using static NGB.Runtime.Tests.Output.WorkbookFixture;

namespace NGB.Runtime.Tests.Output;

public sealed class OutputCellStylesTests
{
    [Theory]
    [InlineData("center", "1", true)]
    [InlineData("left", "true", true)]
    [InlineData("right", "0", false)]
    public void Reads_the_selected_font_fill_alignment_and_individual_borders(string alignment, string wrap, bool wrapped)
    {
        var styles = new WorkbookFixture().Styles;
        styles.Element(Sheet + "fonts")!.Add(new XElement(Sheet + "font",
            new XElement(Sheet + "name", new XAttribute("val", "Aptos Display")),
            new XElement(Sheet + "sz", new XAttribute("val", 16)),
            new XElement(Sheet + "b"), new XElement(Sheet + "i", new XAttribute("val", false)),
            new XElement(Sheet + "color", new XAttribute("theme", 1))));
        styles.Element(Sheet + "fills")!.Add(new XElement(Sheet + "fill",
            new XElement(Sheet + "patternFill", new XElement(Sheet + "fgColor", new XAttribute("rgb", "FF987ABC")))));
        styles.Element(Sheet + "borders")!.Add(new XElement(Sheet + "border",
            new XElement(Sheet + "top", new XAttribute("style", "thin")), new XElement(Sheet + "left")));
        styles.Element(Sheet + "cellXfs")!.Add(new XElement(Sheet + "xf",
            new XAttribute("fontId", 1), new XAttribute("fillId", 1), new XAttribute("borderId", 1),
            new XElement(Sheet + "alignment", new XAttribute("horizontal", alignment), new XAttribute("wrapText", wrap))));

        var style = OutputCellStyles.Read(styles)[1];
        Assert.Equal("Aptos Display", style.Font);
        Assert.Equal(16, style.Size);
        Assert.True(style.Bold);
        Assert.False(style.Italic);
        Assert.Equal("#000000", style.Color);
        Assert.Equal("#987ABC", style.Fill);
        Assert.Equal(alignment, style.Alignment);
        Assert.Equal(wrapped, style.Wrap);
        Assert.True(style.TopBorder);
        Assert.False(style.LeftBorder);
    }

    [Theory]
    [InlineData("auto", "1", false)]
    [InlineData("rgb", "00abcdef", false)]
    [InlineData("theme", "2", true)]
    [InlineData("theme", "tinted", true)]
    [InlineData("rgb", "tomato", true)]
    public void Preserves_supported_colors_and_diagnoses_unrenderable_colors(string attribute, string value, bool invalid)
    {
        var styles = new WorkbookFixture().Styles;
        var color = new XElement(Sheet + "color", new XAttribute(attribute, value == "tinted" ? "1" : value));
        if (value == "tinted")
            color.SetAttributeValue("tint", .3);
        styles.Descendants(Sheet + "font").Single().Add(color);

        if (invalid)
            Assert.Throws<InvalidDataException>(() => OutputCellStyles.Read(styles));
        else
            Assert.Equal(attribute == "auto" ? null : "#abcdef", OutputCellStyles.Read(styles).Single().Color);
    }

    [Theory]
    [InlineData("name", "bad/name")]
    [InlineData("name", "too long")]
    [InlineData("horizontal", "distributed")]
    [InlineData("fill", "gradientFill")]
    [InlineData("fonts", "missing")]
    [InlineData("fonts", "empty")]
    [InlineData("fonts", "large")]
    public void Invalid_style_declarations_fail_compilation(string setting, string value)
    {
        var styles = new WorkbookFixture().Styles;
        if (setting == "name")
            styles.Descendants(Sheet + "font").Single().Add(new XElement(Sheet + "name",
                new XAttribute("val", value == "too long" ? new string('a', 65) : value)));
        else if (setting == "horizontal")
            styles.Descendants(Sheet + "xf").Single().Add(new XElement(Sheet + "alignment", new XAttribute(setting, value)));
        else if (setting == "fill")
            styles.Descendants(Sheet + "fill").Single().Add(new XElement(Sheet + value));
        else if (value == "missing")
            styles.Element(Sheet + "fonts")!.Remove();
        else if (value == "empty")
            styles.Element(Sheet + "fonts")!.RemoveNodes();
        else
            styles.Element(Sheet + "fonts")!.Add(Enumerable.Range(0, 512).Select(_ => new XElement(Sheet + "font")));

        Assert.Throws<InvalidDataException>(() => OutputCellStyles.Read(styles));
    }
}
