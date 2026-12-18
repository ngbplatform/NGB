using System.Text.RegularExpressions;
using System.Xml.Linq;
using NGB.Contracts.Output;
using static NGB.Runtime.Output.OutputTemplatePackage;

namespace NGB.Runtime.Output;

internal static class OutputCellStyles
{
    public static IReadOnlyList<PrintCellStyle> Read(XElement styles)
    {
        var fonts = Children("fonts", "font");
        var fills = Children("fills", "fill");
        var borders = Children("borders", "border");
        var formats = Children("cellXfs", "xf");

        return formats.Select(format =>
        {
            var font = fonts[(int?)format.Attribute("fontId") ?? 0];
            var fill = fills[(int?)format.Attribute("fillId") ?? 0];
            var border = borders[(int?)format.Attribute("borderId") ?? 0];
            if (fill.Element(Sheet + "gradientFill") is not null)
                throw Invalid("Gradient fills are unsupported. Use a solid RGB fill.");

            var alignment = format.Element(Sheet + "alignment");
            var name = (string?)font.Element(Sheet + "name")?.Attribute("val") ?? "Arial";
            if (name.Length > 64 || !Regex.IsMatch(name, @"^[\p{L}\p{N} ._-]+$"))
                throw Invalid("Invalid font family.");

            var horizontal = (string?)alignment?.Attribute("horizontal") ?? "general";
            if (horizontal is not ("general" or "left" or "center" or "right"))
                throw Invalid("Unsupported text alignment.");

            return new PrintCellStyle(
                name,
                OutputTemplate.Dimension(font.Element(Sheet + "sz"), "val", 11, 96),
                Enabled(font.Element(Sheet + "b")), Enabled(font.Element(Sheet + "i")),
                Color(font.Element(Sheet + "color")),
                Color(fill.Element(Sheet + "patternFill")?.Element(Sheet + "fgColor")),
                horizontal,
                (string?)alignment?.Attribute("wrapText") is "1" or "true",
                Edge("top"), 
                Edge("right"),
                Edge("bottom"), 
                Edge("left"));

            bool Edge(string side) => border.Element(Sheet + side)?.Attribute("style") is not null;
        }).ToArray();

        XElement[] Children(string parent, string child)
        {
            var elements = styles.Element(Sheet + parent)?.Elements(Sheet + child).ToArray();
            return elements is { Length: > 0 and <= 512 } ? elements : throw Invalid("Invalid workbook styles.");
        }
    }

    private static bool Enabled(XElement? element)
        => element is not null && ((bool?)element.Attribute("val") ?? true);

    private static string? Color(XElement? element)
    {
        if (element is null || (string?)element.Attribute("auto") == "1")
            return null;

        if ((string?)element.Attribute("theme") is "1" && element.Attribute("tint") is null)
            return "#000000";

        if ((string?)element.Attribute("rgb") is { } rgb && Regex.IsMatch(rgb, @"^[\dA-Fa-f]{8}$"))
            return "#" + rgb[2..];

        throw Invalid("Unsupported color. Use an explicit RGB color.");
    }
}
