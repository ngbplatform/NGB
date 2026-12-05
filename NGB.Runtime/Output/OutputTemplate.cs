using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NGB.Contracts.Output;
using NGB.Contracts.Reporting;
using NGB.Definitions;
using NGB.Metadata.Base;
using NGB.Metadata.Documents.Hybrid;
using static NGB.Runtime.Output.OutputTemplatePackage;

namespace NGB.Runtime.Output;

internal sealed record TemplateSum(string Parameter, string Part, string Column);

internal sealed record TemplateCell(int Column, int Style, string Text, string? Parameter, int ColumnSpan, int RowSpan)
{
    public TemplateSum? Sum { get; init; }
    public PrintImage? Image { get; init; }
    public string? ScalarType { get; init; }
    public string? ScalarValue { get; init; }
}

internal sealed record TemplateRow(double Height, IReadOnlyList<TemplateCell> Cells);

internal sealed record TemplateArea(string Name, IReadOnlyList<TemplateRow> Rows)
{
    public string? RowsPart => PartAfter(OutputTemplateSyntax.RowsPrefix);
    public string? HeaderPart => PartAfter(OutputTemplateSyntax.HeaderPrefix);

    private string? PartAfter(string prefix)
        => Name.StartsWith(prefix, StringComparison.Ordinal) ? Name[prefix.Length..] : null;
}

internal sealed class OutputTemplate
{
    internal const int MaxColumns = 256;
    internal const int MaxRows = 4_096;
    private const int MaxAreas = 64;
    private const int MaxAreaCells = 16_384;
    private const int MaxMergedRanges = 256;
    private const double DefaultColumnWidth = 12;
    private const double MaxColumnWidth = 255;
    private const double DefaultRowHeightPoints = 15;
    private const double MaxRowHeightPoints = 409;
    private const double PixelsPerPoint = 96d / 72;
    private const double DefaultMarginInches = 0.5;
    private const double MaxMarginInches = 3;

    private const string Identifier = "[A-Za-z_][A-Za-z0-9_]*";
    private static readonly Regex Reference = new(@"^\$?([A-Z]{1,3})\$?([1-9][0-9]{0,6})$", RegexOptions.CultureInvariant);
    private static readonly Regex Binding = new(
        @"^\{\{(?<parameter>(?:Sum\.(?<part>" + Identifier + @")\.)?(?<column>" + Identifier + @"))\}\}$",
        RegexOptions.CultureInvariant);

    private readonly record struct Rect(int Top, int Left, int Bottom, int Right)
    {
        public bool Contains(int row, int col) => row >= Top && row <= Bottom && col >= Left && col <= Right;
        public bool Overlaps(Rect other) => Left <= other.Right && Right >= other.Left && Top <= other.Bottom && Bottom >= other.Top;
    }

    public OutputTemplate(OutputTemplatePackage package, OutputTemplateKind kind)
    {
        var workbook = package.Part(package.WorkbookPath);
        var sheet = workbook.Element(Sheet + "sheets")?.Elements(Sheet + "sheet").Single()
            ?? throw Invalid("Expected one output sheet.");
        var title = Required(sheet, "name");
        var sheetPath = package.Related(package.WorkbookPath, "worksheet", (string?)sheet.Attribute(Office + "id")
            ?? throw Invalid("Missing sheet ID."));
        var worksheet = package.Part(sheetPath);

        if ((string?)workbook.Element(Sheet + "workbookPr")?.Attribute("date1904") is "true" or "1"
            || worksheet.Elements().Any(x => x.Name.LocalName is "conditionalFormatting" or "tableParts" or "hyperlinks" or "oleObjects")
            || worksheet.Descendants(Sheet + "f").Any())
        {
            throw Invalid("Unsupported worksheet feature or formula.");
        }

        StyleSheet = package.Part(package.Related(package.WorkbookPath, "styles"));
        Styles = OutputCellStyles.Read(StyleSheet);
        NumberFormats = OutputNumberFormat.Read(StyleSheet);
        var names = workbook.Element(Sheet + "definedNames")?.Elements(Sheet + "definedName") ?? [];
        var ranges = new Dictionary<string, Rect>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            var key = Required(name, "name");
            if (key is "_xlnm.Print_Area" or XlsxFormat.PrintTitles)
                continue;

            var split = name.Value.LastIndexOf('!');
            if (name.Attribute("localSheetId") is not null
                || split < 1
                || name.Value[..split] != title && name.Value[..split] != "'" + title.Replace("'", "''") + "'")
            {
                throw Invalid($"Area '{key}' must refer to the output sheet.");
            }

            var rect = ParseRange(name.Value[(split + 1)..]);
            if (rect.Left != 1
                || rect.Right > MaxColumns
                || rect.Bottom > MaxRows
                || ranges.Values.Any(r => rect.Top <= r.Bottom && rect.Bottom >= r.Top)
                || !ranges.TryAdd(key, rect))
            {
                throw Invalid($"Invalid or overlapping area '{key}'.");
            }
        }

        if (!ranges.ContainsKey(OutputTemplateSyntax.Header)
            || ranges.Count > MaxAreas
            || ranges.Values.Sum(r => (r.Bottom - r.Top + 1) * r.Right) > MaxAreaCells)
        {
            throw Invalid("A bounded Header and sequential named areas are required.");
        }

        Image = OutputTemplateImage.Read(package, worksheet, sheetPath);
        if (Image is not null && (ranges[OutputTemplateSyntax.Header].Top != 1
            || !ranges[OutputTemplateSyntax.Header].Contains(Image.Row, Image.Column)
            || kind == OutputTemplateKind.ReportExport && Image.Column != 1))
        {
            throw Invalid("Image must be placed in the static Header, in column A for a report.");
        }

        var width = ranges.Values.Max(x => x.Right);
        Widths = [.. Enumerable.Repeat(DefaultColumnWidth, width)];

        foreach (var column in worksheet.Descendants(Sheet + "col"))
        {
            var min = (int?)column.Attribute("min") ?? throw Invalid("Missing first column index.");
            var max = (int?)column.Attribute("max") ?? throw Invalid("Missing last column index.");
            var size = Dimension(column, "width", DefaultColumnWidth, MaxColumnWidth);
            if (size == 0 || min < 1 || max < min || max > XlsxFormat.MaxWorksheetColumns
                || (string?)column.Attribute("hidden") is "true" or "1")
                throw Invalid("Invalid or hidden output column.");

            for (var i = min; i <= Math.Min(max, width); i++)
            {
                Widths[i - 1] = size;
            }
        }

        var data = worksheet.Element(Sheet + "sheetData") ?? throw Invalid("Missing worksheet rows.");
        var rows = data
            .Elements(Sheet + "row")
            .ToDictionary(row => (int?)row.Attribute("r") ?? throw Invalid("Missing row index."));
        var merges = worksheet.Descendants(Sheet + "mergeCell")
            .Select(x => ParseRange(Required(x, "ref")))
            .ToArray();

        if (merges.Length > MaxMergedRanges
            || merges.Any(m => !ranges.Values.Any(r => r.Contains(m.Top, m.Left) && r.Contains(m.Bottom, m.Right)))
            || merges.Where((merge, i) => merges.Skip(i + 1).Any(merge.Overlaps)).Any())
        {
            throw Invalid("Invalid merge or merge spanning multiple areas.");
        }

        string[] strings = worksheet.Descendants(Sheet + "c").Any(x => (string?)x.Attribute("t") == "s")
            ? package.Part(package.Related(package.WorkbookPath, "sharedStrings")).Elements(Sheet + "si").Select(PlainString).ToArray()
            : [];

        var areas = new List<TemplateArea>();
        foreach (var (name, rect) in ranges.OrderBy(pair => pair.Value.Top))
        {
            var output = new List<TemplateRow>();
            for (var r = rect.Top; r <= rect.Bottom; r++)
            {
                var row = rows.GetValueOrDefault(r);
                if ((bool?)row?.Attribute("hidden") == true)
                    throw Invalid($"Area '{name}' includes a hidden row.");

                var height = Dimension(row, "ht", DefaultRowHeightPoints, MaxRowHeightPoints);
                var cells = row?.Elements(Sheet + "c")
                    .ToDictionary(c => Address(Required(c, "r"))) ?? [];
                var outputCells = new List<TemplateCell>();

                for (var c = 1; c <= rect.Right; c++)
                {
                    var cell = cells.GetValueOrDefault((r, c));
                    var merge = merges.FirstOrDefault(m => m.Contains(r, c));
                    var logo = Image?.Row == r && Image.Column == c ? Image.Print : null;

                    if (merge != default && (merge.Top != r || merge.Left != c))
                    {
                        if (logo is not null)
                            throw Invalid("Image must start in the first cell of a merge.");

                        continue;
                    }

                    var value = cell?.Element(Sheet + "v")?.Value ?? "";
                    var type = (string?)cell?.Attribute("t");
                    var text = type switch
                    {
                        "s" => strings[int.Parse(value, CultureInfo.InvariantCulture)],
                        "inlineStr" => PlainString(cell!.Element(Sheet + "is") ?? throw Invalid("Missing inline string.")),
                        "b" => value switch { "1" => "TRUE", "0" => "FALSE", _ => throw Invalid("Invalid boolean.") },
                        "d" => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _)
                            ? value : throw Invalid("Invalid date cell."),
                        "str" or "n" or null => value,
                        _ => throw Invalid($"Unsupported cell type in '{name}'.")
                    };

                    var style = (int?)cell?.Attribute("s") ?? 0;
                    if (style < 0 || style >= Styles.Count)
                        throw Invalid($"Invalid style in '{name}'.");

                    if (type is null or "n" && value.Length > 0)
                        text = NumberFormats[style].Display(decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));

                    var match = Binding.Match(text);
                    if (!match.Success && (text.Contains("{{") || text.Contains("}}")))
                        throw Invalid($"Invalid binding in '{name}'.");

                    if (logo is not null && (text.Length > 0 || logo.Height > height * PixelsPerPoint))
                        throw Invalid("The image requires an empty cell and sufficient row height.");

                    var parameter = match.Success ? match.Groups["parameter"].Value : null;
                    outputCells.Add(new(
                        c,
                        style,
                        text,
                        parameter,
                        merge == default ? 1 : merge.Right - merge.Left + 1,
                        merge == default ? 1 : merge.Bottom - merge.Top + 1)
                    {
                        Sum = match.Groups["part"].Success
                            ? new TemplateSum(parameter!, match.Groups["part"].Value, match.Groups["column"].Value)
                            : null,
                        Image = logo,
                        ScalarType = value.Length > 0 && type is (null or "n" or "d" or "b") ? type ?? "n" : null,
                        ScalarValue = value
                    });
                }

                output.Add(new(height, outputCells));
            }

            areas.Add(new(name, output));
        }

        Areas = areas;
        Page = ReadPage(worksheet);

        if (kind == OutputTemplateKind.ReportExport)
            ValidateReport();
    }

    public IReadOnlyList<TemplateArea> Areas { get; }
    public XElement StyleSheet { get; }
    public IReadOnlyList<PrintCellStyle> Styles { get; }
    public OutputNumberFormat[] NumberFormats { get; }
    public double[] Widths { get; }
    public PrintPageSettings Page { get; }
    public OutputTemplateImage? Image { get; }

    public void ValidateDocument(DocumentTypeMetadata metadata)
    {
        foreach (var area in Areas)
        {
            var part = area.RowsPart;
            var table = part is null
                ? metadata.Tables.Single(x => x.Kind == TableKind.Head)
                : metadata.Tables.SingleOrDefault(x => x.Kind == TableKind.Part && x.PartCode == part)
                    ?? throw Invalid($"Unknown table part in '{area.Name}'.");

            if (part is null
                && area.Name is not (OutputTemplateSyntax.Header or OutputTemplateSyntax.Footer or OutputTemplateSyntax.Totals)
                && !(area.HeaderPart is { } headerPart && Areas.Any(x => x.RowsPart == headerPart)))
            {
                throw Invalid($"Unknown document area '{area.Name}'.");
            }

            foreach (var cell in area.Rows.SelectMany(row => row.Cells))
            {
                if (cell.Parameter is not { } key)
                    continue;

                if (cell.Sum is { } sum)
                {
                    var source = metadata.Tables
                        .SingleOrDefault(x => x.Kind == TableKind.Part && x.PartCode == sum.Part);

                    if (area.Name != OutputTemplateSyntax.Totals
                        || source?.Columns.Any(x => x.ColumnName == sum.Column
                            && x.Type is ColumnType.Decimal or ColumnType.Int32 or ColumnType.Int64) != true)
                    {
                        throw Invalid($"Invalid numeric total '{key}' in '{area.Name}'.");
                    }
                }
                else if (!(part is null && key is OutputTemplateSyntax.Number or OutputTemplateSyntax.Status or OutputTemplateSyntax.Display)
                    && table.Columns.All(x => x.ColumnName != key))
                {
                    throw Invalid($"Unknown parameter '{key}' in '{area.Name}'.");
                }
            }
        }
    }

    private void ValidateReport()
    {
        var requiredAreas = Enum.GetValues<ReportRowKind>()
            .Select(OutputTemplateSyntax.ReportBand)
            .Prepend(OutputTemplateSyntax.Header)
            .ToArray();

        foreach (var name in requiredAreas)
        {
            var area = Areas.SingleOrDefault(x => x.Name == name)
                ?? throw Invalid($"Missing area '{name}'.");

            if (name == OutputTemplateSyntax.Header)
            {
                if (area.Rows.SelectMany(x => x.Cells)
                    .Any(x => x.Parameter is not (null or OutputTemplateSyntax.Title or OutputTemplateSyntax.Subtitle)))
                {
                    throw Invalid("Unknown report Header parameter.");
                }
            }
            else if (area.Rows.Count != 1
                || area.Rows[0].Cells.Count != 1
                || area.Rows[0].Cells[0].Parameter != OutputTemplateSyntax.Value)
            {
                throw Invalid($"Area '{name}' must contain one dynamic value cell.");
            }
        }

        if (Areas.Count != requiredAreas.Length)
            throw Invalid("Unexpected report area.");
    }

    private static PrintPageSettings ReadPage(XElement worksheet)
    {
        var setup = worksheet.Element(Sheet + "pageSetup");
        var margins = worksheet.Element(Sheet + "pageMargins");
        var paper = (string?)setup?.Attribute("paperSize") switch
        {
            null or XlsxFormat.LetterPaperCode => "Letter",
            XlsxFormat.A4PaperCode => "A4",
            _ => throw Invalid("Unsupported paper size.")
        };

        var orientation = (string?)setup?.Attribute("orientation") ?? "portrait";
        if (orientation is not ("portrait" or "landscape"))
            throw Invalid("Invalid page orientation.");

        return new(
            paper,
            orientation,
            Dimension(margins, "top", DefaultMarginInches, MaxMarginInches),
            Dimension(margins, "right", DefaultMarginInches, MaxMarginInches),
            Dimension(margins, "bottom", DefaultMarginInches, MaxMarginInches),
            Dimension(margins, "left", DefaultMarginInches, MaxMarginInches));
    }

    internal static double Dimension(XElement? element, string attribute, double fallback, double maximum)
    {
        var value = (double?)element?.Attribute(attribute) ?? fallback;

        return double.IsFinite(value)
            && value >= 0
            && value <= maximum ? value : throw Invalid("Invalid output dimension.");
    }

    private static string PlainString(XElement element)
        => element.Elements().All(x => x.Name == Sheet + "t")
            ? string.Concat(element.Elements(Sheet + "t").Select(text => text.Value))
            : throw Invalid("Rich text is unsupported.");

    private static Rect ParseRange(string text)
    {
        var parts = text.Split(':');
        var (top, left) = Address(parts[0]);
        var (bottom, right) = Address(parts[^1]);

        if (parts.Length > 2 || top > bottom || left > right)
            throw Invalid("Invalid rectangular range.");

        return new(top, left, bottom, right);
    }

    private static (int Row, int Column) Address(string address)
    {
        var match = Reference.Match(address);
        if (!match.Success)
            throw Invalid("Invalid cell address.");

        var column = match.Groups[1].Value.Aggregate(0, (value, c) => value * XlsxFormat.ColumnAlphabetLength + c - 'A' + 1);

        return (int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), column);
    }
}
