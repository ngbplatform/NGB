using NGB.Contracts.Reporting;

namespace NGB.Runtime.Output;

internal static class OutputTemplateSyntax
{
    internal const string Header = "Header";
    internal const string Footer = "Footer";
    internal const string Totals = "Totals";
    internal const string RowsPrefix = "Rows_";
    internal const string HeaderPrefix = "Header_";

    internal const string Number = "Number";
    internal const string Status = "Status";
    internal const string Display = "Display";
    internal const string Title = "Title";
    internal const string Subtitle = "Subtitle";
    internal const string Value = "value";

    internal static string ReportBand(ReportRowKind kind) => "Report" + kind;
}
