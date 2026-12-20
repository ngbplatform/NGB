using System.Diagnostics;
using System.Diagnostics.Metrics;
using NGB.Tools.Diagnostics;

namespace NGB.Runtime.Observability;

public static class NgbFeatureTelemetry
{
    internal const string MeterName = "NGB.Platform";
    internal const string ActivitySourceName = "NGB.Platform.DocumentActionsWorkCenter";

    internal static readonly ActivitySource Activities = new(ActivitySourceName, NgbTrace.Version);
    private static readonly Meter Meter = new(MeterName, NgbTrace.Version);

    internal static readonly Counter<long> DocumentActionExecutions =
        Meter.CreateCounter<long>("ngb.document_action.executions");

    internal static readonly Counter<long> DocumentActionFailures =
        Meter.CreateCounter<long>("ngb.document_action.failures");

    internal static readonly Counter<long> DocumentActionConcurrencyConflicts =
        Meter.CreateCounter<long>("ngb.document_action.concurrency_conflicts");

    internal static readonly Histogram<double> DocumentActionDuration =
        Meter.CreateHistogram<double>("ngb.document_action.duration", "ms");

    internal static readonly Counter<long> DocumentActionResults =
        Meter.CreateCounter<long>("ngb.document_action.results");

    internal static readonly Histogram<double> DeliveryDuration =
        Meter.CreateHistogram<double>("ngb.outbox.delivery.duration", "s");

    internal static readonly Histogram<double> DeliveryAge =
        Meter.CreateHistogram<double>("ngb.outbox.delivery.age", "s");

    internal static readonly Counter<long> OutboxFailures = Meter.CreateCounter<long>("ngb.outbox.failures");
    internal static readonly Counter<long> OutboxProcessed = Meter.CreateCounter<long>("ngb.outbox.processed");

    internal static readonly Counter<long> WorkCenterNotificationsCreated =
        Meter.CreateCounter<long>("ngb.work_center.notifications_created");
    
    internal static readonly Histogram<double> WorkCenterPolicyDuration =
        Meter.CreateHistogram<double>("ngb.work_center.policy_duration", "ms");

    internal static readonly Histogram<double> WorkCenterQueryDuration =
        Meter.CreateHistogram<double>("ngb.work_center.query_duration", "ms");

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
            Meter.CreateObservableGauge("ngb.outbox.pending", () => Volatile.Read(ref _current).Pending);
            Meter.CreateObservableGauge("ngb.outbox.oldest_age", () => Volatile.Read(ref _current).Age, "s");
            Meter.CreateObservableGauge("ngb.work_center.tasks_open", () => Volatile.Read(ref _current).Open);
            Meter.CreateObservableGauge("ngb.work_center.tasks_overdue", () => Volatile.Read(ref _current).Overdue);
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
