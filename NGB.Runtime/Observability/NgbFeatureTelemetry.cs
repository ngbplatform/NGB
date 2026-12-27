using System.Diagnostics;
using System.Diagnostics.Metrics;
using NGB.Tools.Diagnostics;

namespace NGB.Runtime.Observability;

public static class NgbFeatureTelemetry
{
    internal const string MeterName = DiagnosticSources.Platform;
    internal const string ActivitySourceName = DiagnosticSources.DocumentActionsWorkCenter;

    internal static readonly ActivitySource Activities = new(ActivitySourceName, NgbTrace.Version);
    private static readonly Meter Meter = new(MeterName, NgbTrace.Version);

    internal static readonly Counter<long> DocumentActionExecutions =
        Meter.CreateCounter<long>(DiagnosticInstruments.DocumentActionExecutions);

    internal static readonly Counter<long> DocumentActionFailures =
        Meter.CreateCounter<long>(DiagnosticInstruments.DocumentActionFailures);

    internal static readonly Counter<long> DocumentActionConcurrencyConflicts =
        Meter.CreateCounter<long>(DiagnosticInstruments.DocumentActionConcurrencyConflicts);

    internal static readonly Histogram<double> DocumentActionDuration =
        Meter.CreateHistogram<double>(DiagnosticInstruments.DocumentActionDuration, DiagnosticInstruments.Milliseconds);

    internal static readonly Counter<long> DocumentActionResults =
        Meter.CreateCounter<long>(DiagnosticInstruments.DocumentActionResults);

    internal static readonly Histogram<double> DeliveryDuration =
        Meter.CreateHistogram<double>(DiagnosticInstruments.OutboxDeliveryDuration, DiagnosticInstruments.Seconds);

    internal static readonly Histogram<double> DeliveryAge =
        Meter.CreateHistogram<double>(DiagnosticInstruments.OutboxDeliveryAge, DiagnosticInstruments.Seconds);

    internal static readonly Counter<long> OutboxFailures = Meter.CreateCounter<long>(DiagnosticInstruments.OutboxFailures);
    internal static readonly Counter<long> OutboxProcessed = Meter.CreateCounter<long>(DiagnosticInstruments.OutboxProcessed);

    internal static readonly Counter<long> WorkCenterNotificationsCreated =
        Meter.CreateCounter<long>(DiagnosticInstruments.WorkCenterNotificationsCreated);
    
    internal static readonly Histogram<double> WorkCenterPolicyDuration =
        Meter.CreateHistogram<double>(DiagnosticInstruments.WorkCenterPolicyDuration, DiagnosticInstruments.Milliseconds);

    internal static readonly Histogram<double> WorkCenterQueryDuration =
        Meter.CreateHistogram<double>(DiagnosticInstruments.WorkCenterQueryDuration, DiagnosticInstruments.Milliseconds);

    public static void ObserveOperationalHealth(
        long outboxPending,
        double outboxOldestAgeSeconds,
        long workCenterTasksOpen,
        long workCenterTasksOverdue)
    {
        LegacySnapshot.Publish(outboxPending, outboxOldestAgeSeconds, workCenterTasksOpen, workCenterTasksOverdue);
    }

    // Older consumers publish explicitly. Host-owned snapshots must not register a second set of gauges.
    private sealed record LegacySnapshot(long Pending, double Age, long Open, long Overdue)
    {
        private static LegacySnapshot _current = new(0, 0, 0, 0);

        static LegacySnapshot()
        {
            Meter.CreateObservableGauge(DiagnosticInstruments.OutboxPending, () => Volatile.Read(ref _current).Pending);
            Meter.CreateObservableGauge(
                DiagnosticInstruments.OutboxOldestAge,
                () => Volatile.Read(ref _current).Age,
                DiagnosticInstruments.Seconds);
            Meter.CreateObservableGauge(DiagnosticInstruments.WorkCenterTasksOpen, () => Volatile.Read(ref _current).Open);
            Meter.CreateObservableGauge(DiagnosticInstruments.WorkCenterTasksOverdue, () => Volatile.Read(ref _current).Overdue);
        }

        public static void Publish(long pending, double age, long open, long overdue)
        {
            var snapshot = new LegacySnapshot(
                Math.Max(0, pending),
                Math.Max(0, age),
                Math.Max(0, open),
                Math.Max(0, overdue));

            Volatile.Write(ref _current, snapshot);
        }
    }
}
