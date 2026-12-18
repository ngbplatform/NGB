using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static NGB.Runtime.Output.OutputTemplatePackage;

namespace NGB.Runtime.Output;

internal sealed record OutputNumberFormat(string? Format, bool IsDate)
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly Regex DecimalFormat = new(@"^(?:#,##)?0(?:\.0{0,8}#{0,8})?%?$", RegexOptions.CultureInvariant);

    public static OutputNumberFormat[] Read(XElement styles)
    {
        var custom = styles
            .Element(Sheet + "numFmts")?.Elements(Sheet + "numFmt")
            .ToDictionary(x => (int)x.Attribute("numFmtId")!, x => Required(x, "formatCode")) ?? [];

        return styles.Element(Sheet + "cellXfs")!.Elements(Sheet + "xf").Select(x =>
        {
            var id = (int?)x.Attribute("numFmtId") ?? 0;

            return id switch
            {
                0 or 49 => new OutputNumberFormat(null, false),
                1 => new("0", false),
                2 => new("0.00", false),
                3 => new("#,##0", false),
                4 => new("#,##0.00", false),
                9 => new("0%", false),
                10 => new("0.00%", false),
                14 => new("M/d/yy", true),
                21 => new("HH:mm:ss", true),
                22 => new("M/d/yy H:mm", true),
                _ => FromCustom(custom.GetValueOrDefault(id))
            };
        }).ToArray();
    }

    private static OutputNumberFormat FromCustom(string? code)
        => code switch
        {
            "yyyy-mm-dd" => new("yyyy-MM-dd", true),
            "yyyy-mm-dd hh:mm" => new("yyyy-MM-dd HH:mm", true),
            "yyyy-mm-dd hh:mm:ss" => new("yyyy-MM-dd HH:mm:ss", true),
            "hh:mm" => new("HH:mm", true),
            "hh:mm:ss" => new("HH:mm:ss", true),
            _ when code is not null && code.Length <= 32 && DecimalFormat.IsMatch(code) => new(code, false),
            _ => throw Invalid("Unsupported number format.")
        };

    public string Display(JsonElement value)
        => value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => "",
            JsonValueKind.Object when value.TryGetProperty("display", out var label) => label.GetString() ?? "",
            JsonValueKind.String when IsDate && value.TryGetDateTime(out var date) =>
                (date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date).ToString(Format, Culture),
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number when value.TryGetDecimal(out var number) => Display(number),
            JsonValueKind.True => "Yes",
            JsonValueKind.False => "No",
            _ => throw Invalid("Unsupported printable value.")
        };

    public string Display(decimal number) => IsDate
        ? DateTime.FromOADate((double)number).ToString(Format, Culture)
        : number.ToString(Format, Culture);
}
