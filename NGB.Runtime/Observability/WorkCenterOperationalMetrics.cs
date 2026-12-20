using System.Diagnostics.Metrics;
using NGB.Application.Abstractions.Services;
using NGB.Tools.Diagnostics;

namespace NGB.Runtime.Observability;

/// <summary>Host-local measurements. Observable callbacks never perform I/O.</summary>
public sealed class WorkCenterOperationalMetrics : IDisposable
{
    private readonly Meter _meter = new(NgbFeatureTelemetry.MeterName, NgbTrace.Version);
    private readonly TimeProvider _clock;
    private Snapshot? _current;

    public WorkCenterOperationalMetrics(TimeProvider clock)
    {
        _clock = clock;
        _meter.CreateObservableGauge("ngb.outbox.pending", () => Observe(data => data.PendingDeliveryCount));
        _meter.CreateObservableGauge("ngb.outbox.failed", () => Observe(data => data.FailedDeliveryCount));
        _meter.CreateObservableGauge("ngb.outbox.oldest_age", () => Observe(data => data.OldestPendingAgeSeconds), "s");
        _meter.CreateObservableGauge("ngb.work_center.tasks_open", () => Observe(data => data.OpenTaskCount));
        _meter.CreateObservableGauge("ngb.work_center.tasks_overdue", () => Observe(data => data.OverdueTaskCount));
        _meter.CreateObservableGauge("ngb.work_center.snapshot.timestamp", Timestamp, "s");
        _meter.CreateObservableGauge("ngb.work_center.snapshot.age", Age, "s");
    }

    internal void Publish(WorkCenterOperationalHealthSnapshot data)
        => Volatile.Write(ref _current, new Snapshot(_clock.GetUtcNow(), data));

    public bool IsDue => Volatile.Read(ref _current) is not { } snapshot || _clock.GetUtcNow() - snapshot.At >= TimeSpan.FromSeconds(30);

    private IEnumerable<Measurement<T>> Observe<T>(Func<WorkCenterOperationalHealthSnapshot, T> select)
        where T : struct
    {
        var current = Volatile.Read(ref _current);
        if (current is not null && _clock.GetUtcNow() - current.At <= TimeSpan.FromSeconds(90))
            yield return new Measurement<T>(select(current.Data));
    }

    private IEnumerable<Measurement<long>> Timestamp()
    {
        if (Volatile.Read(ref _current) is { } current)
            yield return new Measurement<long>(current.At.ToUnixTimeSeconds());
    }

    private IEnumerable<Measurement<double>> Age()
    {
        if (Volatile.Read(ref _current) is { } current)
            yield return new Measurement<double>(Math.Max(0, (_clock.GetUtcNow() - current.At).TotalSeconds));
    }

    public void Dispose() => _meter.Dispose();

    private sealed record Snapshot(DateTimeOffset At, WorkCenterOperationalHealthSnapshot Data);
}
