using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;
using NGB.Tools.Diagnostics;

namespace NGB.BackgroundJobs.Observability;

internal sealed class JobTelemetry : JobFilterAttribute, IClientFilter, IServerFilter, IElectStateFilter
{
    private const string TraceKey = "NgbTraceParent";
    private const string RunKey = "NgbRunId";
    private const string ScopeKey = "NgbJobScope";
    private static readonly Meter Meter = new(DiagnosticSources.BackgroundJobs, NgbTrace.Version);
    private static readonly Histogram<double> Runs =
        Meter.CreateHistogram<double>(DiagnosticInstruments.JobDuration, DiagnosticInstruments.Seconds);
    private static readonly Histogram<double> QueueAge =
        Meter.CreateHistogram<double>(DiagnosticInstruments.JobQueueAge, DiagnosticInstruments.Seconds);
    private static readonly Counter<long> NotificationFailures =
        Meter.CreateCounter<long>(DiagnosticInstruments.JobNotificationFailures);
    private static readonly Counter<long> Increments = Meter.CreateCounter<long>(DiagnosticInstruments.JobIncrements);
    private static readonly Histogram<long> Values = Meter.CreateHistogram<long>(DiagnosticInstruments.JobValues);

    // Job parameters and business keys must never become metric labels.
    private static readonly FrozenSet<string> RegisteredMetrics = new[]
    {
        "audit.changes_trigger_present",
        "audit.events_count",
        "audit.events_trigger_present",
        "audit.missing_triggers",
        "audit.orphan_changes",
        "diff_current",
        "diff_previous",
        "diff_total",
        "drift_detected",
        "execution_lock_lost",
        "finalized_count",
        "has_failures",
        "health_ok",
        "periods_checked",
        "periods_scanned",
        "periods_total",
        "posted_count",
        "problem",
        "problem_count",
        "registers_failed",
        "registers_ok",
        "registers_total",
        "runner_missing",
        "schemas_total",
        "schemas_validated",
        "skipped_no_implementation",
        "stale_count",
        "stale_rows_logged",
        "validations",
        "validations_total",
        "warnings_logged",
    }.ToFrozenSet(StringComparer.Ordinal);

    public void OnStateElection(ElectStateContext context)
    {
        if (!QueueAge.Enabled
            || context.CurrentState != EnqueuedState.StateName
            || context.CandidateState.Name != ProcessingState.StateName)
        {
            return;
        }

        // The current Enqueued state is still readable before Hangfire replaces it.
        // CreatedAt includes scheduled delays and every previous attempt.
        var started = DateTime.UtcNow;
        try
        {
            var state = context.Connection.GetStateData(context.BackgroundJob.Id);
            if (state?.Name == EnqueuedState.StateName
                && state.Data.TryGetValue(nameof(EnqueuedState.EnqueuedAt), out var raw)
                && !string.IsNullOrWhiteSpace(raw))
            {
                var enqueued = JobHelper.DeserializeDateTime(raw);
                QueueAge.TryRecord(Math.Max(0, (started - enqueued).TotalSeconds));
            }
        }
        catch (Exception)
        {
            // Missing state or incompatible storage metadata must not change the election.
        }
    }

    internal static void NotificationFailed() => NotificationFailures.TryAdd(1);

    internal static void RecordValue(string name, long value, bool increment)
    {
        if (!RegisteredMetrics.Contains(name))
            return;

        var tag = new KeyValuePair<string, object?>(DiagnosticMetricTags.JobMetric, name);
        if (!increment)
            Values.TryRecord(value, tag);
        else if (value > 0)
            Increments.TryAdd(value, tag);
    }

    public void OnCreating(CreatingContext context)
    {
        if (!NgbTrace.HasListeners || Activity.Current is null)
            return;

        using var producerScope = NgbTrace.Begin(DiagnosticOperations.JobEnqueue, ActivityKind.Producer);
        var producer = producerScope.Span;
        if (NgbTrace.Capture(producer, true) is { } parent)
            context.SetJobParameter(TraceKey, parent);

        for (var current = Activity.Current; current is not null; current = current.Parent)
        {
            if (current.GetCustomProperty(RunKey) is string runId)
            {
                context.SetJobParameter(RunKey, runId);
                break;
            }
        }
    }

    public void OnCreated(CreatedContext context)
    {
    }

    public void OnPerforming(PerformingContext context)
    {
        if (!NgbTrace.HasListeners)
            return;

        var job = context.BackgroundJob;
        string? parent = null;
        string? runId = null;

        try
        {
            parent = context.GetJobParameter<string>(TraceKey);
            runId = context.GetJobParameter<string>(RunKey);
        }
        catch (InvalidOperationException)
        {
            // Missing or malformed technical metadata must not prevent execution.
        }

        var scope = NgbTrace.StartConsumer(DiagnosticOperations.JobExecute, parent);
        context.Items[ScopeKey] = scope;
        scope.Span?.SetTag(DiagnosticAttributes.HangfireJobId, job.Id);

        if (Guid.TryParseExact(runId, "N", out _))
            AttachRun(scope.Span, runId);
    }

    public void OnPerformed(PerformedContext context)
    {
        if (context.Items.TryGetValue(ScopeKey, out var value) && value is NgbTrace.ConsumerScope scope)
        {
            if (scope.Span is { } span)
            {
                var cancelled = context.Exception switch
                {
                    JobAbortedException => true,
                    OperationCanceledException { InnerException: TimeoutException } => false,
                    OperationCanceledException error => error.CancellationToken.IsCancellationRequested
                        || span.GetTagItem(DiagnosticAttributes.Outcome) is DiagnosticJobOutcomes.Cancelled,
                    _ => context.Canceled
                };

                if (cancelled)
                    span.SetTag(DiagnosticAttributes.Outcome, DiagnosticJobOutcomes.Cancelled);
                else if (context.Exception is not null)
                    span.SetStatus(ActivityStatusCode.Error);
            }

            scope.Dispose();
        }
    }

    internal static void AttachRun(Activity? activity, string runId)
    {
        activity?.SetCustomProperty(RunKey, runId);
        activity?.SetTag(DiagnosticAttributes.RunId, runId);
    }

    internal static void Record(string outcome, long started)
    {
        Activity.Current?.SetTag(DiagnosticAttributes.Outcome, outcome);
        Runs.TryRecord(
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            new KeyValuePair<string, object?>(DiagnosticAttributes.Outcome, outcome));
    }
}
