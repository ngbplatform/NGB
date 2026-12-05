using System.Xml.Linq;
using NGB.Contracts.Reporting;

namespace NGB.Runtime.Reporting;

public sealed partial class ReportXlsxExportService
{
    private const string CenterAlignment = "center";
    private static readonly XName FormatIdAttribute = "numFmtId";
    private static readonly XName StyleFormatIdAttribute = "xfId";
    private static readonly XName ColorAttribute = "rgb";

    private enum NumberFormat
    {
        General = 0,
        Integer = 164,
        Decimal = 165,
        Date = 166,
        DateTime = 167,
        Time = 168
    }

    private sealed record StyleBand(ReportRowKind Kind, string? Fill, NumberFormat[] Formats);

    private static readonly NumberFormat[] SummaryFormats = [NumberFormat.General, NumberFormat.Integer, NumberFormat.Decimal];

    // Excel stores the zero-based position in cellXfs as the style of each cell.
    private static readonly StyleBand[] StyleBands =
    [
        new(ReportRowKind.Detail, null, [.. SummaryFormats, NumberFormat.Date, NumberFormat.DateTime, NumberFormat.Time]),
        new(ReportRowKind.Header, "FFF3F4F6", [.. SummaryFormats, NumberFormat.Date, NumberFormat.DateTime]),
        new(ReportRowKind.Group, "FFF9FAFB", SummaryFormats),
        new(ReportRowKind.Subtotal, "FFEEF2FF", SummaryFormats),
        new(ReportRowKind.Total, "FFE0E7FF", SummaryFormats)
    ];

    private static readonly Dictionary<(ReportRowKind, NumberFormat), uint> StyleIds = StyleBands
        .SelectMany(band => band.Formats.Select(format => (band.Kind, format)))
        .Select((key, index) => (key, index))
        .ToDictionary(item => item.key, item => (uint)item.index);

    private static uint ResolveStyleId(ReportRowKind kind, string valueType)
    {
        var format = valueType switch
        {
            ReportValueTypes.Date => NumberFormat.Date,
            ReportValueTypes.DateTime or ReportValueTypes.DateTimeOffset => NumberFormat.DateTime,
            ReportValueTypes.Time => NumberFormat.Time,
            _ when ReportValueTypes.IsIntegral(valueType) => NumberFormat.Integer,
            _ when ReportValueTypes.IsFractional(valueType) => NumberFormat.Decimal,
            _ => NumberFormat.General
        };

        if (StyleIds.TryGetValue((kind, format), out var styleId))
            return styleId;

        return StyleIds.TryGetValue((kind, NumberFormat.General), out styleId)
            ? styleId
            : StyleIds[(ReportRowKind.Detail, format)];
    }

    private static string BuildStylesXml()
    {
        // Excel reserves the first two fills for none and gray125.
        var fills = new List<XElement> { PatternFill("none"), PatternFill("gray125") };
        var cellFormats = new List<XElement>();
        foreach (var band in StyleBands)
        {
            var fillId = 0;
            if (band.Fill is { } color)
            {
                fillId = fills.Count;
                fills.Add(PatternFill("solid",
                    new XElement(NsSpreadsheet + "fgColor", new XAttribute(ColorAttribute, color)),
                    new XElement(NsSpreadsheet + "bgColor", new XAttribute("indexed", 64))));
            }

            foreach (var format in band.Formats)
            {
                cellFormats.Add(BuildCellFormat(format, fillId, band.Kind == ReportRowKind.Header));
            }
        }

        return ToXmlString(new XElement(NsSpreadsheet + "styleSheet",
            StyleCollection("numFmts",
                CustomFormat(NumberFormat.Integer, "#,##0"),
                CustomFormat(NumberFormat.Decimal, "#,##0.00"),
                CustomFormat(NumberFormat.Date, "yyyy-mm-dd"),
                CustomFormat(NumberFormat.DateTime, "yyyy-mm-dd hh:mm:ss"),
                CustomFormat(NumberFormat.Time, "hh:mm:ss")),
            StyleCollection("fonts", Font(bold: false), Font(bold: true)),
            StyleCollection("fills", fills),
            StyleCollection("borders", Border(horizontalLines: false), Border(horizontalLines: true)),
            StyleCollection("cellStyleXfs", BaseFormat(NumberFormat.General, 0, 0, 0)),
            StyleCollection("cellXfs", cellFormats),
            StyleCollection("cellStyles", new XElement(NsSpreadsheet + "cellStyle",
                new XAttribute("name", "Normal"),
                new XAttribute(StyleFormatIdAttribute, 0),
                new XAttribute("builtinId", 0)))));
    }

    private static XElement StyleCollection(string name, params IEnumerable<XElement> elements)
    {
        var collection = new XElement(NsSpreadsheet + name, elements);
        collection.SetAttributeValue("count", collection.Elements().Count());
        return collection;
    }

    private static XElement CustomFormat(NumberFormat format, string code)
        => new(NsSpreadsheet + "numFmt", new XAttribute(FormatIdAttribute, (int)format), new XAttribute("formatCode", code));

    private static XElement PatternFill(string pattern, params XElement[] colors)
        => new(NsSpreadsheet + "fill",
            new XElement(NsSpreadsheet + "patternFill", new XAttribute("patternType", pattern), colors));

    private static XElement Font(bool bold)
        => new(NsSpreadsheet + "font",
            bold ? new XElement(NsSpreadsheet + "b") : null,
            FontProperty("sz", 11),
            new XElement(NsSpreadsheet + "color", new XAttribute("theme", 1)),
            FontProperty("name", "Calibri"),
            FontProperty("family", 2));

    private static XElement FontProperty(string name, object value)
        => new(NsSpreadsheet + name, new XAttribute("val", value));

    private static XElement Border(bool horizontalLines)
    {
        return new XElement(NsSpreadsheet + "border",
            new XElement(NsSpreadsheet + "left"),
            new XElement(NsSpreadsheet + "right"),
            Edge("top"),
            Edge("bottom"),
            new XElement(NsSpreadsheet + "diagonal"));

        XElement Edge(string name)
        {
            var edge = new XElement(NsSpreadsheet + name);
            if (horizontalLines)
                edge.Add(new XAttribute("style", "thin"), new XElement(NsSpreadsheet + "color", new XAttribute(ColorAttribute, "FFD1D5DB")));

            return edge;
        }
    }

    private static XElement BaseFormat(NumberFormat format, int fontId, int fillId, int borderId)
        => new(NsSpreadsheet + "xf",
            new XAttribute(FormatIdAttribute, (int)format),
            new XAttribute("fontId", fontId),
            new XAttribute("fillId", fillId),
            new XAttribute("borderId", borderId));

    private static XElement BuildCellFormat(NumberFormat format, int fillId, bool centered)
    {
        var emphasisId = fillId > 0 ? 1 : 0;
        var xf = BaseFormat(format, fontId: emphasisId, fillId, borderId: emphasisId);
        xf.Add(new XAttribute(StyleFormatIdAttribute, 0),
            new XAttribute("applyFont", emphasisId),
            new XAttribute("applyFill", emphasisId),
            new XAttribute("applyBorder", emphasisId),
            new XAttribute("applyNumberFormat", format == NumberFormat.General ? 0 : 1),
            new XElement(NsSpreadsheet + "alignment",
                new XAttribute("vertical", CenterAlignment),
                new XAttribute("horizontal", centered ? CenterAlignment : "left"),
                new XAttribute("wrapText", 1)));
        return xf;
    }
}
