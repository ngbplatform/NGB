using System.Diagnostics;
using System.Diagnostics.Metrics;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.Server;
using NGB.Tools.Diagnostics;

namespace NGB.BackgroundJobs.Observability;

internal sealed class JobTelemetry : JobFilterAttribute, IClientFilter, IServerFilter
{
    private const string TraceKey = "NgbTraceParent";
    private const string RunKey = "NgbRunId";
    private const string ScopeKey = "NgbJobScope";
    private static readonly Meter Meter = new("NGB.BackgroundJobs", NgbTrace.Version);
    private static readonly Histogram<double> Runs = Meter.CreateHistogram<double>("ngb.job.duration", "s");
    private static readonly Histogram<double> QueueAge = Meter.CreateHistogram<double>("ngb.job.queue.age", "s");

    public void OnCreating(CreatingContext context)
    {
        if (!NgbTrace.HasListeners || Activity.Current is null)
            return;

        using var producer = NgbTrace.Start("job.enqueue", ActivityKind.Producer);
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
        var job = context.BackgroundJob;
        if (QueueAge.Enabled)
            QueueAge.Record(Math.Max(0, (DateTime.UtcNow - job.CreatedAt).TotalSeconds));

        if (!NgbTrace.HasListeners)
            return;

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

        var scope = NgbTrace.StartConsumer("job.execute", parent);
        context.Items[ScopeKey] = scope;
        scope.Span?.SetTag("hangfire.job.id", job.Id);

        if (Guid.TryParseExact(runId, "N", out _))
            AttachRun(scope.Span, runId);
    }

    public void OnPerformed(PerformedContext context)
    {
        if (context.Items.TryGetValue(ScopeKey, out var value) && value is NgbTrace.ConsumerScope scope)
        {
            if (context.Exception is not null)
                scope.Span?.SetStatus(ActivityStatusCode.Error);

            scope.Dispose();
        }
    }

    internal static void AttachRun(Activity? activity, string runId)
    {
        activity?.SetCustomProperty(RunKey, runId);
        activity?.SetTag("run.id", runId);
    }

    internal static void Record(string outcome, long started)
    {
        Activity.Current?.SetTag("outcome", outcome);
        Runs.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>("outcome", outcome));
    }
}
