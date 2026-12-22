using Microsoft.Extensions.Logging;
using NGB.Tools.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;

namespace NGB.OpenTelemetry;

internal sealed class DiagnosticLogExport(ObservabilityOptions options, LogLevel minimumLevel, ResourceBuilder resource)
{
    private const int QueueCapacity = 2048;
    private const int BatchSize = 256;

    public ILoggerFactory CreateFactory() => LoggerFactory.Create(builder =>
        builder.SetMinimumLevel(minimumLevel).AddOpenTelemetry(ConfigureLogging));

    private void ConfigureLogging(OpenTelemetryLoggerOptions logging)
    {
        logging.SetResourceBuilder(resource);
        logging.IncludeScopes = false;
        logging.IncludeFormattedMessage = true;
        logging.AddProcessor(new ProjectedContext());
        logging.AddOtlpExporter(ConfigureExporter);
    }

    private void ConfigureExporter(OtlpExporterOptions exporter, LogRecordExportProcessorOptions processor)
    {
        options.ConfigureLogs(exporter);
        processor.ExportProcessorType = ExportProcessorType.Batch;
        processor.BatchExportProcessorOptions.MaxQueueSize = QueueCapacity;
        processor.BatchExportProcessorOptions.MaxExportBatchSize = BatchSize;
    }

    private sealed class ProjectedContext : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord record)
        {
            // Preserve the original context even when the ambient activity has changed.
            var projected = (DiagnosticLogRecord)record.Attributes!;
            record.Timestamp = projected.Timestamp;
            record.TraceId = projected.TraceId;
            record.SpanId = projected.SpanId;
            record.TraceState = null;
        }
    }
}
