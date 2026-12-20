using System.Diagnostics.Metrics;
using FluentAssertions;
using NGB.Application.Abstractions.Services;
using NGB.Runtime.Observability;
using Xunit;

namespace NGB.Runtime.Tests.Observability;

[Collection(TelemetrySerialCollection.Name)]
public sealed class NgbFeatureTelemetryTests
{
    [Fact]
    public void Host_snapshot_expires_without_reporting_an_empty_queue()
    {
        var values = new Dictionary<string, double>();
        var clock = new TestClock();
        using var first = new WorkCenterOperationalMetrics(clock);
        using var second = new WorkCenterOperationalMetrics(clock);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter.Name == NgbFeatureTelemetry.MeterName && instrument.IsObservable)
                    current.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            values[instrument.Name] = value);
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
            values[instrument.Name] = value);
        listener.Start();

        first.IsDue.Should().BeTrue();
        first.Publish(new WorkCenterOperationalHealthSnapshot(12, 3, 900, 8, 1));
        first.IsDue.Should().BeFalse();
        second.IsDue.Should().BeTrue();
        listener.RecordObservableInstruments();
        values["ngb.outbox.failed"].Should().Be(3);
        values["ngb.work_center.snapshot.age"].Should().Be(0);

        clock.Seconds = 30;
        first.IsDue.Should().BeTrue();
        clock.Seconds = 91;
        values.Clear();
        listener.RecordObservableInstruments();
        values.Should().NotContainKey("ngb.outbox.failed");
        values["ngb.work_center.snapshot.age"].Should().Be(91);
        second.Publish(new WorkCenterOperationalHealthSnapshot(0, 0, 0, 0, 0));
        listener.RecordObservableInstruments();
        values["ngb.outbox.failed"].Should().Be(0);
    }

    private sealed class TestClock : TimeProvider
    {
        public int Seconds { get; set; }

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    [Fact]
    public void Operational_health_gauges_clamp_negative_values_and_publish_current_values()
    {
        var measurements = new Dictionary<string, double>(StringComparer.Ordinal);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == NgbFeatureTelemetry.MeterName)
                    meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>(
            (instrument, value, _, _) => measurements[instrument.Name] = value);
        listener.SetMeasurementEventCallback<double>(
            (instrument, value, _, _) => measurements[instrument.Name] = value);
        listener.Start();

        NgbFeatureTelemetry.ObserveOperationalHealth(-1, -2.5, -3, -4);
        listener.RecordObservableInstruments();

        measurements["ngb.outbox.pending"].Should().Be(0);
        measurements["ngb.outbox.oldest_age"].Should().Be(0);
        measurements["ngb.work_center.tasks_open"].Should().Be(0);
        measurements["ngb.work_center.tasks_overdue"].Should().Be(0);

        NgbFeatureTelemetry.ObserveOperationalHealth(11, 12.5, 13, 14);
        listener.RecordObservableInstruments();

        measurements["ngb.outbox.pending"].Should().Be(11);
        measurements["ngb.outbox.oldest_age"].Should().Be(12.5);
        measurements["ngb.work_center.tasks_open"].Should().Be(13);
        measurements["ngb.work_center.tasks_overdue"].Should().Be(14);
    }
}
