using System.Runtime.CompilerServices;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Reporting;
using NGB.Persistence.Reporting;
using NGB.Definitions;
using NGB.Runtime.Output;
using NGB.Runtime.Reporting.Streaming;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Reporting;

public sealed class ReportDownloadService(
    IEnumerable<IStreamingReportExecutor> executors,
    IReportDefinitionProvider definitions,
    IReportLayoutValidator validator,
    ReportVariantRequestResolver variants,
    ReportFilterScopeExpander filters,
    IReportReadSession session,
    IStreamingReportExportService exporter)
    : IReportDownloadService, IExternalReportDownloadService
{
    private const string ParameterSeparator = "  ·  ";

    private readonly OutputTemplateRegistry? _templates;
    private readonly ReportXlsxExportService? _templateWriter;

    public ReportDownloadService(
        IEnumerable<IStreamingReportExecutor> executors,
        IReportDefinitionProvider definitions,
        IReportLayoutValidator validator,
        ReportVariantRequestResolver variants,
        ReportFilterScopeExpander filters,
        IReportReadSession session,
        IStreamingReportExportService exporter,
        OutputTemplateRegistry templates,
        ReportXlsxExportService templateWriter)
        : this(executors, definitions, validator, variants, filters, session, exporter)
    {
        _templates = templates;
        _templateWriter = templateWriter;
    }

    public Task<IReportDownload> PrepareAsync(
        string reportCode,
        ReportExportRequestDto request,
        CancellationToken ct)
        => NgbTrace.MeasureAsync(
            DiagnosticOperations.ReportDownloadPrepare,
            (Service: this, reportCode, request),
            static (state, token) => state.Service.PrepareCoreAsync(state.reportCode, state.request, token),
            ct);

    public Task<IReportDownload> PrepareExternalAsync(
        string reportCode,
        ReportExportRequestDto request,
        Func<ReportSheetDto, ReportSheetRowDto, ReportSheetRowDto> project,
        CancellationToken ct)
        => PrepareCoreAsync(reportCode, request, ct, project ?? throw new ArgumentNullException(nameof(project)));

    private async Task<IReportDownload> PrepareCoreAsync(
        string reportCode,
        ReportExportRequestDto request,
        CancellationToken ct,
        Func<ReportSheetDto, ReportSheetRowDto, ReportSheetRowDto>? project = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var definition = await definitions.GetDefinitionAsync(reportCode, ct);
        var execution = await variants.ResolveAsync(
            reportCode,
            new(request.Layout, request.Filters, request.Parameters, request.VariantCode),
            ct);

        validator.Validate(definition, execution);
        execution = await filters.ExpandAsync(new(definition), ReportEngine.NormalizeRequestMaps(execution), ct);

        var executor = executors.SingleOrDefault(x => string.Equals(x.ReportCode, reportCode, StringComparison.OrdinalIgnoreCase))
            ?? executors.Single(x => x.ReportCode == PlannedReportStreamingExecutor.FallbackReportCode);

        var prepared = executor.Prepare(definition, execution with
        {
            VariantCode = null,
            Cursor = null,
            Offset = 0
        });

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            await session.BeginAsync(lifetime.Token);
        }
        catch
        {
            lifetime.Dispose();
            throw;
        }
        
        var rows = executor.ReadAsync(prepared, lifetime.Token).GetAsyncEnumerator(lifetime.Token);
        
        try
        {
            // Establish the schema and surface validation/query errors before HTTP headers are sent.
            var hasFirst = await rows.MoveNextAsync();
            var sheet = executor.Template(prepared);
            var output = _templates?.Find(OutputTemplateKind.ReportExport, reportCode);

            if (output is not null)
            {
                if (sheet.Columns.Count is 0 or > XlsxFormat.MaxWorksheetColumns)
                    throw new NgbInvariantViolationException("Report exceeds the worksheet column limits.");

                if (definition.Mode == ReportExecutionMode.Composable && execution.Parameters is { Count: > 0 } values)
                {
                    var labels = (definition.Parameters ?? [])
                        .Where(parameter => values.ContainsKey(parameter.Code))
                        .Select(parameter => $"{parameter.Label ?? parameter.Code}: {values[parameter.Code]}");

                    var subtitle = string.Join(ParameterSeparator, labels);
                    if (subtitle.Length > 0)
                        sheet = sheet with { Meta = (sheet.Meta ?? new()) with { Subtitle = subtitle } };
                }
            }

            return new Download(sheet, rows, hasFirst, session, exporter, lifetime, output, _templateWriter, project);
        }
        catch
        {
            try
            {
                await rows.DisposeAsync();
            }
            finally
            {
                try
                {
                    await session.EndAsync(CancellationToken.None);
                }
                finally
                {
                    lifetime.Dispose();
                }
            }
            throw;
        }
    }

    private sealed class Download(
        ReportSheetDto template,
        IAsyncEnumerator<ReportRowWrite> rows,
        bool hasFirst,
        IReportReadSession session,
        IStreamingReportExportService exporter,
        CancellationTokenSource lifetime,
        OutputTemplate? output,
        ReportXlsxExportService? templateWriter,
        Func<ReportSheetDto, ReportSheetRowDto, ReportSheetRowDto>? project)
        : IReportDownload
    {
        private bool _written;
        private bool _disposed;

        public string? Title => template.Meta?.Title;

        public async Task WriteAsync(Stream destination, CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_written)
                throw new InvalidOperationException("An export can only be written once.");

            _written = true;

            using var measurement = NgbTrace.Measure(DiagnosticOperations.ReportDownloadWrite);
            measurement.Span?.SetTag(DiagnosticAttributes.TemplateKind, output is null ? "standard" : "custom");

            try
            {
                await using var registration = ct.Register(lifetime.Cancel);
                if (output is null)
                {
                    await exporter.WriteXlsxAsync(destination, template, ReadRows(lifetime.Token), lifetime.Token);
                }
                else
                {
                    await templateWriter!.WriteXlsxAsync(
                        destination,
                        template,
                        ReadRows(lifetime.Token),
                        XlsxFormat.MaxWorksheetRows,
                        lifetime.Token,
                        new ReportTemplateFormat(output));
                }
            }
            catch (Exception error)
            {
                NgbTrace.RecordFailure(measurement.Span, error, ct);
                throw;
            }
        }

        private async IAsyncEnumerable<ReportSheetRowDto> ReadRows([EnumeratorCancellation] CancellationToken ct)
        {
            var hasRow = hasFirst;
            var ordinal = 0;

            while (hasRow)
            {
                ct.ThrowIfCancellationRequested();

                if (rows.Current.Ordinal != ordinal++)
                    throw new NgbInvariantViolationException("A streaming export must emit each row exactly once in order.");

                yield return project is null ? rows.Current.Row : project(template, rows.Current.Row);

                hasRow = await rows.MoveNextAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                await rows.DisposeAsync();
            }
            finally
            {
                try
                {
                    await session.EndAsync(CancellationToken.None);
                }
                finally
                {
                    lifetime.Dispose();
                }
            }
        }
    }
}
