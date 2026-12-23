using System.Collections.Frozen;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Exporter;

namespace NGB.OpenTelemetry;

/// <summary>
/// Observe the SDK independently of its transport. Never log endpoints, exception text or collector responses.
/// The SDK event source and processor instruments are process-wide, just like the NGB provider.
/// </summary>
internal sealed class ExportMonitor : EventListener, IHostedService
{
    internal const string MeterName = "NGB.OTLP";
    private const string ExporterSource = "OpenTelemetry-Exporter-OpenTelemetryProtocol";
    private const string ProcessorMeter = "otel.sdk.experimental";
    private const string Spans = "otel.sdk.processor.span.processed";
    private const string Logs = "otel.sdk.processor.log.processed";
    private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);
    private static readonly FrozenSet<string> FailureEvents = new[]
    {
        "FailedToReachCollector", "RequestTimedOut", "OperationUnexpectedlyCanceled", "TransientHttpError",
        "HttpRequestFailed", "ExportFailure", "ResponseDeserializationFailed", "ResponseDiscardedDueToSizeLimit"
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly Meter _meter = new(MeterName);
    private readonly MeterListener _processors = new();
    private readonly Timer _timer;
    private readonly Signal[] _signals;

    public ExportMonitor(ObservabilityOptions options)
    {
        var signals = new List<Signal>();
        if (options.Tracing)
            signals.Add(options.TraceDelivery);
        if (options.Metrics)
            signals.Add(options.MetricDelivery);
        if (options.LogsMinimumLevel.HasValue)
            signals.Add(options.LogDelivery);

        _signals = signals.ToArray();
        if (options.Metrics)
        {
            _meter.CreateObservableCounter(
                "ngb.otlp.export.failures",
                () => _signals.Select(s => s.Sample(s.Failures)));

            _meter.CreateObservableCounter(
                "ngb.otlp.queue.dropped",
                () => _signals.Where(s => s.Name != "metrics").Select(s => s.Sample(s.Dropped)));

            _meter.CreateObservableCounter(
                "ngb.otlp.serialization.dropped",
                () => _signals.Select(s => s.Sample(s.SerializationDrops)));

            _meter.CreateObservableCounter(
                "ngb.otlp.size.dropped",
                () => _signals.Select(s => s.Sample(s.SizeDrops)));

            _meter.CreateObservableCounter(
                "ngb.otlp.rejected",
                () => _signals.Select(s => s.Sample(s.Rejected)));

            _meter.CreateObservableGauge(
                "ngb.otlp.last_success",
                () => _signals.Where(s => s.LastSuccess > 0).Select(s => s.Sample(s.LastSuccess)), "s");
        }

        _processors.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == ProcessorMeter && (instrument.Name == Spans || instrument.Name == Logs))
                listener.EnableMeasurementEvents(instrument);
        };

        _processors.SetMeasurementEventCallback<long>((instrument, count, tags, _) =>
            Processed(instrument.Name, count, tags));

        _timer = new Timer(Report);
        // Subscribe only after initialization. EventListener also visits already running exporters.
        EventSourceCreated += (_, args) =>
        {
            if (args.EventSource!.Name == ExporterSource)
                EnableEvents(args.EventSource, EventLevel.Informational);
        };
    }

    internal sealed class Signal(string name, Uri endpoint, OtlpExportProtocol protocol, string grpcPath)
    {
        private long _failures;
        private long _dropped;
        private long _serializationDrops;
        private long _sizeDrops;
        private long _rejected;
        private long _lastSuccess;
        private long _reportedFailures;
        private long _reportedDropped;
        private long _reportedSerialization;
        private long _reportedSize;
        private long _reportedRejected;

        public string Name => name;
        public string Endpoint { get; } = endpoint.AbsoluteUri.TrimEnd('/') + (protocol == OtlpExportProtocol.Grpc ? grpcPath : "/v1/" + name);
        public long Failures => Interlocked.Read(ref _failures);
        public long Dropped => Interlocked.Read(ref _dropped);
        public long SerializationDrops => Interlocked.Read(ref _serializationDrops);
        public long SizeDrops => Interlocked.Read(ref _sizeDrops);
        public long Rejected => Interlocked.Read(ref _rejected);
        public long LastSuccess => Interlocked.Read(ref _lastSuccess);

        public Measurement<long> Sample(long value) => new(value, new KeyValuePair<string, object?>("signal", Name));

        public void Success() => Interlocked.Exchange(ref _lastSuccess, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        public void Failure() => Interlocked.Increment(ref _failures);
        public void Drop(long count) => Interlocked.Add(ref _dropped, count);
        public void SerializationFailed(long count) => Interlocked.Add(ref _serializationDrops, count);
        public void TooLarge(long count) => Interlocked.Add(ref _sizeDrops, count);
        public void Reject(long count) => Interlocked.Add(ref _rejected, count);

        private static long Delta(long current, ref long previous)
            => current - Interlocked.Exchange(ref previous, current);

        public void Report(TextWriter output)
        {
            var failedRequests = Delta(Failures, ref _reportedFailures);
            var lostItems = Delta(Dropped, ref _reportedDropped);
            var serialization = Delta(SerializationDrops, ref _reportedSerialization);
            var size = Delta(SizeDrops, ref _reportedSize);
            var rejected = Delta(Rejected, ref _reportedRejected);

            if (failedRequests > 0 || lostItems > 0 || serialization > 0 || size > 0 || rejected > 0)
            {
                output.WriteLine($"NGB OTLP warning [{Name}] failed requests={failedRequests}, "
                    + $"queue drops={lostItems}, serialization drops={serialization}, size drops={size}, "
                    + $"rejected={rejected}, last success (Unix seconds, 0=none)={LastSuccess}");
            }
        }
    }

    internal IReadOnlyList<Signal> Signals => _signals;

    protected override void OnEventWritten(EventWrittenEventArgs data) => Observe(data.EventName, data.Payload);

    internal void Observe(string? eventName, IReadOnlyList<object?>? payload)
    {
        if (payload is not [string endpoint, ..])
            return;

        foreach (var signal in _signals)
        {
            // Drop events identify the signal, not the endpoint. A buffer resize alone is not a drop.
            if (eventName == "MetricPointDroppedDueToSizeLimit" && signal.Name == "metrics")
                signal.TooLarge(1);
            else if (signal.Name.Equals(endpoint, StringComparison.OrdinalIgnoreCase) && payload is [_, long count, ..])
            {
                if (eventName == "BatchDroppedDueToSerializationFailure")
                    signal.SerializationFailed(count);
                else if (eventName == "RequestDiscardedDueToSizeLimit")
                    signal.TooLarge(count);
            }
            else if (signal.Endpoint == endpoint)
            {
                if (eventName == "ExportSuccess")
                    signal.Success();
                else if (eventName is not null && FailureEvents.Contains(eventName))
                    signal.Failure();
            }
        }
    }

    internal void Processed(string instrument, long count, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags)
        {
            if (tag is not { Key: TelemetryAttributes.ErrorType, Value: "queue_full" })
                continue;

            var name = instrument == Spans ? "traces" : "logs";
            foreach (var signal in _signals)
            {
                if (signal.Name == name)
                    signal.Drop(count);
            }
        }
    }

    // Keep console I/O off request threads and outside Serilog's OTLP sink.
    internal void Report(object? state)
    {
        var output = state as TextWriter ?? Console.Error;
        try
        {
            foreach (var signal in _signals)
            {
                signal.Report(output);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // A closed stderr pipe must not terminate the process.
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _processors.Start();
        _timer.Change(WarningInterval, WarningInterval);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    public override void Dispose()
    {
        _timer.Dispose();
        _processors.Dispose();
        _meter.Dispose();
        base.Dispose();
    }
}
