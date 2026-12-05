using NGB.Contracts.Services;

namespace NGB.Contracts.Output;

public sealed record DocumentPrintPreview(string Title, DocumentDto? Document, PrintSheet? Sheet);

public sealed record PrintSheet(
    IReadOnlyList<double> Widths,
    IReadOnlyList<PrintCellStyle> Styles,
    IReadOnlyList<PrintSection> Sections,
    PrintPageSettings Page);

public sealed record PrintPageSettings(
    string Paper,
    string Orientation,
    double Top,
    double Right,
    double Bottom,
    double Left);

public sealed record PrintCellStyle(
    string Font,
    double Size,
    bool Bold,
    bool Italic,
    string? Color,
    string? Fill,
    string Alignment,
    bool Wrap,
    bool TopBorder,
    bool RightBorder,
    bool BottomBorder,
    bool LeftBorder);

public sealed record PrintSection(IReadOnlyList<PrintRow> Header, IReadOnlyList<PrintRow> Rows);

public sealed record PrintRow(double Height, IReadOnlyList<PrintCell> Cells);

public sealed record PrintCell(string Text, int Style, int ColumnSpan, int RowSpan)
{
    public PrintImage? Image { get; init; }
}

public sealed record PrintImage(string Source, int Width, int Height, string Description);
