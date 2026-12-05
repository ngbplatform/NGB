using System.Xml.Linq;
using NGB.Contracts.Reporting;
using NGB.Runtime.Output;

namespace NGB.Runtime.Reporting;

internal sealed class ReportTemplateFormat
{
    private readonly Dictionary<ReportRowKind, TemplateRow> _bands;
    private readonly Dictionary<(int Base, int NumberFormat), int> _styles = [];
    private readonly XElement _formats;
    private readonly XElement[] _baseStyles;
    private int _styleCount;

    public ReportTemplateFormat(OutputTemplate template)
    {
        Template = template;
        StyleSheet = new XElement(template.StyleSheet);
        _formats = StyleSheet.Element(OutputTemplatePackage.Sheet + "cellXfs")!;
        _baseStyles = _formats.Elements().ToArray();
        _styleCount = _baseStyles.Length;
        _bands = Enum.GetValues<ReportRowKind>()
            .ToDictionary(kind => kind, kind => template.Areas
                .Single(x => x.Name == OutputTemplateSyntax.ReportBand(kind)).Rows
                .Single());
    }

    public OutputTemplate Template { get; }
    public XElement StyleSheet { get; }
    public IReadOnlyList<TemplateRow> Heading => Template.Areas.Single(x => x.Name == OutputTemplateSyntax.Header).Rows;
    public double Height(ReportRowKind kind) => _bands[kind].Height;

    public uint Style(ReportRowKind kind, string valueType)
    {
        var style = _bands[kind].Cells[0].Style;
        var numberFormat = valueType switch
        {
            ReportValueTypes.Date => 14,
            ReportValueTypes.DateTime or ReportValueTypes.DateTimeOffset => 22,
            ReportValueTypes.Time => 21,
            _ => 0
        };

        if (numberFormat == 0 || (int?)_baseStyles[style].Attribute("numFmtId") > 0)
            return (uint)style;

        if (!_styles.TryGetValue((style, numberFormat), out var index))
        {
            var clone = new XElement(_baseStyles[style]);
            clone.SetAttributeValue("numFmtId", numberFormat);
            clone.SetAttributeValue("applyNumberFormat", 1);
            index = _styleCount++;
            _formats.Add(clone);
            _formats.SetAttributeValue("count", _styleCount);
            _styles.Add((style, numberFormat), index);
        }

        return (uint)index;
    }
}
