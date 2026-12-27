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
    private TaskCompletionSource<WorkCenterOperationalHealthSnapshot>? _refresh;

    public WorkCenterOperationalMetrics(TimeProvider clock)
    {
        _clock = clock;
        _meter.CreateObservableGauge(DiagnosticInstruments.OutboxPending, () => Observe(data => data.PendingDeliveryCount));
        _meter.CreateObservableGauge(DiagnosticInstruments.OutboxFailed, () => Observe(data => data.FailedDeliveryCount));
        _meter.CreateObservableGauge(
            DiagnosticInstruments.OutboxOldestAge,
            () => Observe(data => data.OldestPendingAgeSeconds),
            DiagnosticInstruments.Seconds);
        _meter.CreateObservableGauge(DiagnosticInstruments.WorkCenterTasksOpen, () => Observe(data => data.OpenTaskCount));
        _meter.CreateObservableGauge(DiagnosticInstruments.WorkCenterTasksOverdue, () => Observe(data => data.OverdueTaskCount));
        _meter.CreateObservableGauge(DiagnosticInstruments.WorkCenterSnapshotTimestamp, Timestamp, DiagnosticInstruments.Seconds);
        _meter.CreateObservableGauge(DiagnosticInstruments.WorkCenterSnapshotAge, Age, DiagnosticInstruments.Seconds);
    }

    internal void Publish(WorkCenterOperationalHealthSnapshot data)
        => Volatile.Write(ref _current, new Snapshot(_clock.GetUtcNow(), data));

    // The caller that wins owns the scoped reader until its I/O has completed.
    // A health check can join an active read, but never returns a cached success.
    internal async Task<WorkCenterOperationalHealthSnapshot> RefreshAsync(
        Func<CancellationToken, Task<WorkCenterOperationalHealthSnapshot>> read,
        CancellationToken ct)
    {
        var pending = new TaskCompletionSource<WorkCenterOperationalHealthSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var active = Interlocked.CompareExchange(ref _refresh, pending, null);
            if (active is null)
                break;

            try
            {
                return await active.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The owner was cancelled. Retry using this scope and its own deadline.
            }
        }

        WorkCenterOperationalHealthSnapshot result;
        try
        {
            result = await read(ct);
            Publish(result);
        }
        catch (Exception error)
        {
            Volatile.Write(ref _refresh, null);
            pending.SetException(error);
            return await pending.Task;
        }

        Volatile.Write(ref _refresh, null);
        pending.SetResult(result);
        return result;
    }

    public bool IsDue => Volatile.Read(ref _current) is not { } snapshot
        || _clock.GetUtcNow() - snapshot.At >= WorkCenterMetricTiming.RefreshInterval;

    private IEnumerable<Measurement<T>> Observe<T>(Func<WorkCenterOperationalHealthSnapshot, T> select)
        where T : struct
    {
        var current = Volatile.Read(ref _current);
        if (current is not null && _clock.GetUtcNow() - current.At <= WorkCenterMetricTiming.SnapshotLifetime)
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
