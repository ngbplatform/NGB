using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using Hangfire;
using Hangfire.Client;
using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;
using Hangfire.Storage;
using Moq;
using NGB.BackgroundJobs.Contracts;
using NGB.BackgroundJobs.Observability;
using NGB.Tools.Diagnostics;

namespace NGB.BackgroundJobs.Tests.Observability;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class JobTelemetryCollection
{
    public const string Name = "Hangfire telemetry";
}

[Collection(JobTelemetryCollection.Name)]
public sealed class JobTelemetryTests
{
    [Fact]
    public void Diagnostic_projection_accepts_every_registered_job_outcome()
    {
        Enum.GetNames<PlatformJobRunOutcome>().Should().OnlyContain(name => DiagnosticJobOutcomes.IsKnown(name));
    }

    [Fact]
    public void No_tracer_leaves_ordinary_jobs_and_their_ambient_context_untouched()
    {
        var filter = new JobTelemetry();
        var job = Job.FromExpression(() => Console.WriteLine());
        var storage = Mock.Of<JobStorage>();
        var connection = new Mock<IStorageConnection>(MockBehavior.Strict);
        var creating = new CreatingContext(new CreateContext(storage, connection.Object, job, new EnqueuedState()));
        var background = new BackgroundJob("43", job, DateTime.UtcNow);
        var performing = new PerformingContext(new PerformContext(storage, connection.Object, background, Mock.Of<IJobCancellationToken>()));
        using var ambient = new Activity("client").Start();

        filter.OnCreating(creating);
        filter.OnCreated(new CreatedContext(creating, background, false, null));
        filter.OnStateElection(Election(connection.Object, EnqueuedState.StateName, ProcessingState.StateName));
        filter.OnPerforming(performing);
        filter.OnPerformed(new PerformedContext(performing, null, false, null));

        creating.Parameters.Should().BeEmpty();
        Activity.Current.Should().BeSameAs(ambient);
        connection.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ActivitySamplingResult.None)]
    [InlineData(ActivitySamplingResult.AllDataAndRecorded)]
    public void Malformed_parameters_and_missing_producer_context_do_not_block_the_job(ActivitySamplingResult sampling)
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Operations",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => sampling
        };
        ActivitySource.AddActivityListener(listener);
        var filter = new JobTelemetry();
        var job = Job.FromExpression(() => Console.WriteLine());
        var storage = Mock.Of<JobStorage>();
        var connection = new Mock<IStorageConnection>();
        connection.Setup(item => item.GetJobParameter("43", "NgbTraceParent")).Returns("malformed-json");
        var creating = new CreatingContext(new CreateContext(storage, connection.Object, job, new EnqueuedState()));
        var background = new BackgroundJob("43", job, DateTime.UtcNow);
        var performing = new PerformingContext(new PerformContext(storage, connection.Object, background, Mock.Of<IJobCancellationToken>()));

        filter.OnCreating(creating);
        creating.Parameters.Should().BeEmpty();
        using var ambient = new Activity("legacy").SetIdFormat(ActivityIdFormat.Hierarchical).Start();
        filter.OnCreating(creating);
        creating.Parameters.Should().NotContainKey("NgbRunId");
        filter.OnPerforming(performing);
        var execution = Activity.Current;
        if (sampling == ActivitySamplingResult.None)
        {
            execution.Should().BeNull();
        }
        else
        {
            execution.Should().NotBeNull();
            execution!.Links.Should().BeEmpty();
            execution.ParentId.Should().BeNull();
        }

        var performed = new PerformedContext(performing, null, false, new InvalidOperationException());
        filter.OnPerformed(performed);
        Activity.Current.Should().BeSameAs(ambient);
        performed.Items["NgbJobScope"] = "unrelated";
        filter.OnPerformed(performed);
        Activity.Current.Should().BeSameAs(ambient);
    }

    [Theory]
    [InlineData("shutdown", true)]
    [InlineData("runner", true)]
    [InlineData("aborted", true)]
    [InlineData("filter", true)]
    [InlineData("timeout", false)]
    [InlineData("unexpected", false)]
    public void Only_expected_cancellation_leaves_the_job_span_without_an_error(string reason, bool cancelled)
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Operations",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        using var parent = new Activity("test").Start();
        var filter = new JobTelemetry();
        var background = new BackgroundJob("43", Job.FromExpression(() => Console.WriteLine()), DateTime.UtcNow);
        var context = new PerformingContext(new PerformContext(
            Mock.Of<JobStorage>(),
            Mock.Of<IStorageConnection>(),
            background,
            Mock.Of<IJobCancellationToken>()));
        filter.OnPerforming(context);
        var span = Activity.Current!;
        if (reason == "runner")
            JobTelemetry.Record(DiagnosticJobOutcomes.Cancelled, Stopwatch.GetTimestamp());

        Exception? error = reason switch
        {
            "shutdown" => new OperationCanceledException(new CancellationToken(canceled: true)),
            "aborted" => new JobAbortedException(),
            "filter" => null,
            "timeout" => new TaskCanceledException("private", new TimeoutException()),
            _ => new OperationCanceledException()
        };
        filter.OnPerformed(new PerformedContext(context, null, reason == "filter", error));

        span.Status.Should().Be(cancelled ? ActivityStatusCode.Unset : ActivityStatusCode.Error);
        span.StatusDescription.Should().BeNull();
        if (cancelled)
            span.GetTagItem("outcome").Should().Be("Cancelled");
        Activity.Current.Should().BeSameAs(parent);
    }

    [Fact]
    public void Final_snapshot_emits_only_registered_measurements_once_per_run()
    {
        var samples = new List<(string Instrument, string? Key, long Value)>();
        using var meter = new MeterListener
        {
            InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter.Name == "NGB.BackgroundJobs")
                    current.EnableMeasurementEvents(instrument);
            }
        };
        meter.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (!tags.IsEmpty)
                tags.ToArray().Should().ContainSingle(tag => tag.Key == "job.metric");

            samples.Add((instrument.Name, tags.IsEmpty ? null : (string?)tags[0].Value, value));
        });
        meter.Start();
        var metrics = new JobRunMetrics();
        metrics.Set("posted_count", 1);
        metrics.Set("posted_count", 10);
        metrics.Increment("posted_count", 2);
        metrics.Increment("execution_lock_lost");
        metrics.Increment("execution_lock_lost", 2);
        metrics.Increment("problem", -1);
        metrics.Set("canary", 123);

        var snapshot = metrics.Snapshot();
        snapshot.Should().Contain("canary", 123);
        samples.Should().BeEmpty();
        JobRunMetrics.Finish(metrics).Should().BeEquivalentTo(snapshot);
        JobRunMetrics.Finish(metrics).Should().BeEquivalentTo(snapshot);
        var other = Mock.Of<IJobRunMetrics>(run => run.Snapshot() == snapshot);
        JobRunMetrics.Finish(other).Should().BeSameAs(snapshot);
        JobTelemetry.NotificationFailed();

        samples.Should().BeEquivalentTo(new (string, string?, long)[]
        {
            ("ngb.job.values", "posted_count", 12),
            ("ngb.job.increments", "execution_lock_lost", 3),
            ("ngb.job.notification.failures", null, 1)
        });
    }

    [Fact]
    public void Queue_time_uses_the_latest_enqueue_and_ignores_missing_or_corrupt_state()
    {
        var queueAges = new List<double>();
        using var meter = new MeterListener
        {
            InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Name == "ngb.job.queue.age")
                    current.EnableMeasurementEvents(instrument);
            }
        };
        meter.SetMeasurementEventCallback<double>((_, value, _, _) => queueAges.Add(value));
        meter.Start();

        var connection = new Mock<IStorageConnection>(MockBehavior.Strict);
        var filter = new JobTelemetry();
        filter.OnStateElection(Election(connection.Object, ScheduledState.StateName, ProcessingState.StateName));
        filter.OnStateElection(Election(connection.Object, EnqueuedState.StateName, DeletedState.StateName));
        connection.VerifyNoOtherCalls();

        var election = Election(connection.Object, EnqueuedState.StateName, ProcessingState.StateName);
        connection.Setup(item => item.GetStateData("42")).Throws<InvalidOperationException>();
        filter.OnStateElection(election);
        connection.Setup(item => item.GetStateData("42")).Returns((StateData)null!);
        filter.OnStateElection(election);

        var state = new StateData { Name = ScheduledState.StateName, Data = new Dictionary<string, string>() };
        connection.Setup(item => item.GetStateData("42")).Returns(state);
        filter.OnStateElection(election);
        state.Name = EnqueuedState.StateName;
        filter.OnStateElection(election);
        state.Data["EnqueuedAt"] = "";
        filter.OnStateElection(election);
        state.Data["EnqueuedAt"] = "invalid";
        filter.OnStateElection(election);
        queueAges.Should().BeEmpty();

        state.Data["EnqueuedAt"] = JobHelper.SerializeDateTime(DateTime.UtcNow.AddSeconds(-3));
        filter.OnStateElection(election);
        queueAges.Should().ContainSingle().Which.Should().BeInRange(2, 60);
        election.CandidateState.Name.Should().Be(ProcessingState.StateName);
    }

    private static ElectStateContext Election(IStorageConnection connection, string current, string next)
    {
        var job = Job.FromExpression(() => Console.WriteLine());
        var background = new BackgroundJob("42", job, DateTime.UtcNow.AddHours(-2));
        var candidate = Mock.Of<IState>(state => state.Name == next);
        var change = new ApplyStateContext(Mock.Of<JobStorage>(), connection, Mock.Of<IWriteOnlyTransaction>(),
            background, candidate, current);

        return new ElectStateContext(change);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Continuations_start_new_traces_and_do_not_replace_the_original_run(bool fail)
    {
        using var source = new ActivitySource("NGB.Operations");
        using var listener = new ActivityListener
        {
            ShouldListenTo = item => item.Name == "NGB.Operations",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        var filter = new JobTelemetry();
        var job = Job.FromExpression(() => Console.WriteLine());
        var storage = Mock.Of<JobStorage>();
        var connection = new Mock<IStorageConnection>();
        var creating = new CreatingContext(new CreateContext(storage, connection.Object, job, new EnqueuedState()));
        using var root = source.StartActivity("job.execute");
        var runId = Guid.NewGuid().ToString("N");
        JobTelemetry.AttachRun(root, runId);
        filter.OnCreating(creating);
        var traceParent = (string)creating.Parameters["NgbTraceParent"];
        traceParent.Should().StartWith($"00-{root!.TraceId}-").And.EndWith("-01");
        creating.Parameters["NgbRunId"].Should().Be(runId);

        connection.Setup(item => item.GetJobParameter("42", "NgbTraceParent")).Returns($"\"{traceParent}\"");
        connection.Setup(item => item.GetJobParameter("42", "NgbRunId")).Returns($"\"{runId}\"");
        var background = new BackgroundJob("42", job, DateTime.UtcNow.AddSeconds(-3));
        var performing = new PerformingContext(new PerformContext(storage, connection.Object, background, Mock.Of<IJobCancellationToken>()));
        filter.OnPerforming(performing);
        var execution = Activity.Current!;
        execution.TraceId.Should().NotBe(root.TraceId);
        execution.ParentId.Should().BeNull();
        execution.Links.Should().ContainSingle(link => link.Context.TraceId == root.TraceId);
        execution.GetTagItem("run.id").Should().Be(runId);
        execution.GetTagItem("hangfire.job.id").Should().Be("42");
        var error = fail ? new InvalidOperationException("private") : null;
        filter.OnPerformed(new PerformedContext(performing, null, false, error));
        Activity.Current.Should().BeSameAs(root);
        execution.Status.Should().Be(fail ? ActivityStatusCode.Error : ActivityStatusCode.Unset);
    }
}
