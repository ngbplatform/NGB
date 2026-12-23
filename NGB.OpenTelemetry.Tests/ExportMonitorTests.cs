using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class ExportMonitorTests
{
    private const string Collector = "https://receiver.example/tenant/v1/";

    [Fact]
    public async Task Only_matching_exporters_and_queue_losses_update_the_fixed_series()
    {
        var settings = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["Observability:Logs:Enabled"] = "true",
            ["Observability:Otlp:Endpoint"] = "https://receiver.example/tenant/"
        };
        using var monitor = new ExportMonitor(ObservabilityOptions.Read(settings, "test")!);
        await monitor.StartAsync(default);
        using var meter = new Meter("otel.sdk.experimental");
        var spans = meter.CreateCounter<long>("otel.sdk.processor.span.processed");
        var logs = meter.CreateCounter<long>("otel.sdk.processor.log.processed");
        var other = meter.CreateCounter<long>("otel.sdk.unrelated");
        var full = new KeyValuePair<string, object?>("error.type", "queue_full");
        spans.Add(2, full);
        logs.Add(5, full);
        other.Add(8, full);
        logs.Add(3, new KeyValuePair<string, object?>("error.type", "already_shutdown"));
        logs.Add(1, new KeyValuePair<string, object?>("error.type", 42));
        spans.Add(1, new KeyValuePair<string, object?>("component", "batch"));
        monitor.Observe("ExportSuccess", [Collector + "metrics", "canary"]);
        monitor.Observe("ExportFailure", [Collector + "traces", "canary"]);
        monitor.Observe("BufferExceededMaxSize", ["Traces", 1024]);
        monitor.Observe("BatchDroppedDueToSerializationFailure", ["Traces", 3L, "canary"]);
        monitor.Observe("RequestDiscardedDueToSizeLimit", ["Logs", 7L, 2048, 1024]);
        monitor.Observe("RequestDiscardedDueToSizeLimit", ["Logs"]);
        monitor.Observe("BatchExportedAsMultipleRequests", ["Metrics", 5L]);
        monitor.Observe("ExportFailure", ["https://foreign.example/v1/traces"]);
        monitor.Observe("ExportFailure", []);
        monitor.Observe("ExportFailure", null);
        monitor.Observe("ExportFailure", [42]);
        monitor.Observe(null, [Collector + "logs"]);
        monitor.Observe("Unexpected", [Collector + "logs"]);

        var traces = monitor.Signals.Single(s => s.Name == "traces");
        traces.Failures.Should().Be(1);
        traces.Dropped.Should().Be(2);
        traces.LastSuccess.Should().Be(0);
        monitor.Signals.Single(s => s.Name == "logs").Dropped.Should().Be(5);
        monitor.Signals.Single(s => s.Name == "metrics").LastSuccess.Should().BePositive();

        using var listener = new MeterListener();
        var samples = new Dictionary<string, long>();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == ExportMonitor.MeterName)
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            samples[instrument.Name + "/" + tags.ToArray().Single().Value] = value);
        listener.Start();
        listener.RecordObservableInstruments();
        samples["ngb.otlp.export.failures/traces"].Should().Be(1);
        samples["ngb.otlp.queue.dropped/logs"].Should().Be(5);
        samples["ngb.otlp.serialization.dropped/traces"].Should().Be(3);
        samples["ngb.otlp.size.dropped/logs"].Should().Be(7);
        samples["ngb.otlp.size.dropped/traces"].Should().Be(0);
        samples["ngb.otlp.rejected/metrics"].Should().Be(0);
        samples["ngb.otlp.last_success/metrics"].Should().BePositive();
        samples.Should().NotContainKey("ngb.otlp.last_success/traces").And.NotContainKey("ngb.otlp.queue.dropped/metrics");

        using var writer = new StringWriter();
        monitor.Report(writer);
        monitor.Report(writer);
        writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(2);
        writer.ToString().Should().Contain("[traces] failed requests=1, queue drops=2")
            .And.Contain("queue drops=5").And.NotContain("canary").And.NotContain("receiver.example");
        monitor.Report(null);
        monitor.Observe("BatchDroppedDueToSerializationFailure", ["Traces", 2L, "canary"]);
        monitor.Observe("MetricPointDroppedDueToSizeLimit", ["canary", 1024]);
        monitor.Signals.Single(s => s.Name == "logs").Reject(4);
        using var losses = new StringWriter();
        monitor.Report(losses);
        monitor.Report(losses);
        losses.ToString().Should().Contain("serialization drops=2").And.Contain("size drops=1")
            .And.Contain("rejected=4").And.NotContain("canary");
        losses.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(3);
        monitor.Observe("ResponseDiscardedDueToSizeLimit", [Collector + "metrics", -1L, 1024]);
        monitor.Signals.Single(s => s.Name == "metrics").Failures.Should().Be(1);
        await monitor.StopAsync(default);
    }

    [Fact]
    public void A_closed_warning_stream_does_not_break_the_application()
    {
        var settings = new ConfigurationManager { ["Observability:Enabled"] = "true" };
        using var monitor = new ExportMonitor(ObservabilityOptions.Read(settings, "test")!);
        using var closed = new StringWriter();
        closed.Dispose();
        monitor.Signals.First().Failure();
        monitor.Report(closed);
        using var broken = new BrokenWriter();
        monitor.Signals.First().Failure();
        monitor.Report(broken);
    }

    private sealed class BrokenWriter : StringWriter
    {
        public override void WriteLine(string? value) => throw new IOException();
    }
}
