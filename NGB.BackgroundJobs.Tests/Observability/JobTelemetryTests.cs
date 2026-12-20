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
using NGB.BackgroundJobs.Observability;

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
        queueAges.Should().ContainSingle(age => age >= 3);
        var error = fail ? new InvalidOperationException("private") : null;
        filter.OnPerformed(new PerformedContext(performing, null, false, error));
        Activity.Current.Should().BeSameAs(root);
        execution.Status.Should().Be(fail ? ActivityStatusCode.Error : ActivityStatusCode.Unset);
    }
}
