using System.Text.Json;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Output;
using NGB.Core.Security;
using NGB.Definitions;
using NGB.Runtime.Reporting;
using NGB.Runtime.Security;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Output;

internal sealed class DocumentPrintService(
    IDocumentService documents,
    INgbAccessChecker access,
    OutputTemplateRegistry templates,
    ReportXlsxExportService? exporter = null)
    : IDocumentPrintService, IDocumentWorkbookService
{
    private const int MaxPreviewCells = 100_000;
    private const int MaxPreviewCharacters = 2_000_000;

    public Task<DocumentPrintPreview> PrepareAsync(string documentType, Guid id, CancellationToken ct)
        => NgbTrace.MeasureAsync(
            DiagnosticOperations.PrintPrepare,
            (Service: this, documentType, id),
            static (state, token) => state.Service.PrepareCoreAsync(state.documentType, state.id, token),
            ct);

    public async Task WriteAsync(string documentType, Guid id, Stream destination, CancellationToken ct)
    {
        var rows = new List<DocumentWorkbookRow>();
        await PrepareCoreAsync(documentType, id, ct, rows);
        var template = templates.Find(OutputTemplateKind.DocumentPrint, documentType)
            ?? throw new NgbArgumentInvalidException(nameof(documentType), "A print template is required.");

        await (exporter ?? new ReportXlsxExportService()).WriteDocumentAsync(destination, template, rows, documentType, ct);
    }

    private async Task<DocumentPrintPreview> PrepareCoreAsync(
        string documentType,
        Guid id,
        CancellationToken ct,
        List<DocumentWorkbookRow>? workbook = null)
    {
        await access.RequireAsync(NgbResourceKinds.Document, documentType, NgbPermissionActions.View, ct);
        await access.RequireAsync(NgbResourceKinds.Document, documentType, NgbPermissionActions.Print, ct);

        var document = await documents.GetByIdAsync(documentType, id, ct);
        var title = document.Display ?? document.Number ?? documentType;
        var template = templates.Find(OutputTemplateKind.DocumentPrint, documentType);

        if (template is null)
            return new(title, document, null);

        var sections = new List<PrintSection>();
        var fields = new Dictionary<string, JsonElement>(document.Payload.Fields ?? new Dictionary<string, JsonElement>())
        {
            [OutputTemplateSyntax.Number] = JsonSerializer.SerializeToElement(document.Number),
            [OutputTemplateSyntax.Status] = JsonSerializer.SerializeToElement(document.Status.ToString()),
            [OutputTemplateSyntax.Display] = JsonSerializer.SerializeToElement(document.Display)
        };

        var totals = template.Areas.SingleOrDefault(area => area.Name == OutputTemplateSyntax.Totals);
        if (totals is not null)
        {
            var sums = totals.Rows
                .SelectMany(row => row.Cells)
                .Select(cell => cell.Sum)
                .OfType<TemplateSum>()
                .Distinct();

            foreach (var binding in sums)
            {
                decimal sum = 0;

                foreach (var row in document.Payload.Parts?.GetValueOrDefault(binding.Part)?.Rows ?? [])
                {
                    ct.ThrowIfCancellationRequested();

                    var value = row.GetValueOrDefault(binding.Column);
                    if (value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                        sum += value.GetDecimal();
                }

                fields[binding.Parameter] = JsonSerializer.SerializeToElement(sum);
            }
        }

        var cells = 0;
        long characters = 0;

        foreach (var area in template.Areas)
        {
            if (area.HeaderPart is not null)
                continue;

            if (area.RowsPart is { } part)
            {
                var header = template.Areas.SingleOrDefault(x => x.HeaderPart == part);
                var headings = header is null ? [] : Bind(header, fields);
                var rows = new List<PrintRow>();

                foreach (var record in document.Payload.Parts?.GetValueOrDefault(part)?.Rows ?? [])
                {
                    rows.AddRange(Bind(area, record));
                }

                sections.Add(new(headings, rows));
            }
            else
            {
                sections.Add(new([], Bind(area, fields)));
            }
        }

        return new(title, null, new(template.Widths, template.Styles, sections, template.Page));

        PrintRow[] Bind(TemplateArea area, IReadOnlyDictionary<string, JsonElement> values)
            => area.Rows.Select(row =>
            {
                ct.ThrowIfCancellationRequested();

                cells += row.Cells.Count;
                if (cells > MaxPreviewCells)
                    throw new NgbArgumentInvalidException(nameof(document), "Printable document exceeds the cell limit.");

                var bound = row.Cells.Select(cell =>
                {
                    var text = cell.Parameter is null
                        ? cell.Text
                        : template.NumberFormats[cell.Style].Display(values.GetValueOrDefault(cell.Parameter));

                    characters += text.Length;
                    if (characters > MaxPreviewCharacters)
                        throw new NgbArgumentInvalidException(nameof(document), "Printable document exceeds the text limit.");

                    return new PrintCell(text, cell.Style, cell.ColumnSpan, cell.RowSpan) { Image = cell.Image };
                }).ToArray();

                workbook?.Add(new DocumentWorkbookRow(row, values));
                return new PrintRow(row.Height, bound);
            }).ToArray();
    }
}
