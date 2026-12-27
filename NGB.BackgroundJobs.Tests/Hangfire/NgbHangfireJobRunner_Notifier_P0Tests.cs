using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using NGB.BackgroundJobs.Contracts;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.BackgroundJobs.Infrastructure;
using NGB.BackgroundJobs.Observability;
using NGB.BackgroundJobs.Tests.Observability;
using NGB.BackgroundJobs.Tests.TestDoubles;
using NGB.Persistence.BackgroundJobs;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Hangfire;

[Collection(JobTelemetryCollection.Name)]
public sealed class NgbHangfireJobRunner_Notifier_P0Tests
{
    [Theory]
    [InlineData(true, false, "Cancelled")]
    [InlineData(false, false, "Failed")]
    [InlineData(false, true, "Failed")]
    public async Task Early_lock_failures_record_exactly_one_run_and_preserve_the_original_exception(
        bool cancelled,
        bool executionLock,
        string expected)
    {
        var samples = new List<object?>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meter) =>
            {
                if (instrument.Name == "ngb.job.duration")
                    meter.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) => samples.Add(tags.ToArray().ToDictionary()["outcome"]));
        listener.Start();

        Exception original = cancelled ? new OperationCanceledException() : new IOException("offline");
        var provider = new Mock<IBackgroundJobExecutionLockProvider>(MockBehavior.Strict);
        var (runner, notifier, connection) = CreateRunner(executionLocks: provider.Object);
        var acquire = connection.Setup(item => item.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()));
        if (executionLock)
        {
            acquire.Returns(new DummyDisposable());
            provider.Setup(item => item.TryAcquireAsync(It.IsAny<BackgroundJobExecutionLockRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(original);
        }
        else
        {
            acquire.Throws(original);
        }

        Func<Task> run = () => runner.RunAsync("platform.schema.validate", Mock.Of<IJobCancellationToken>());

        var error = await run.Should().ThrowAsync<Exception>();
        error.Which.Should().BeSameAs(original);
        notifier.Results.Should().BeEmpty();
        samples.Should().ContainSingle().Which.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("job.execute")]
    [InlineData("request")]
    public async Task WhenJobSucceedsAndNoProblem_DoesNotNotify(string? operation)
    {
        using var ambient = operation is null ? null : new Activity(operation).Start();
        var jobId = "platform.schema.validate";

        var (runner, notifier, connection) = CreateRunner(
            jobsFactory: metrics => new IPlatformBackgroundJob[] { new SucceedingJob(jobId, metrics) });

        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        await runner.RunAsync(jobId, token.Object);

        notifier.Results.Should().BeEmpty();
        Activity.Current.Should().BeSameAs(ambient);
        if (operation == "job.execute")
        {
            Guid.TryParseExact(ambient!.GetTagItem("run.id") as string, "N", out _).Should().BeTrue();
            ambient.GetTagItem("outcome").Should().Be("Succeeded");
        }
        else
        {
            ambient?.GetTagItem("run.id").Should().BeNull();
        }
    }

    [Fact]
    public async Task WhenJobSucceedsButMarksProblem_NotifiesOnce()
    {
        var jobId = "platform.schema.validate";

        var (runner, notifier, connection) = CreateRunner(
            jobsFactory: metrics => new IPlatformBackgroundJob[] { new SucceedingButProblemJob(jobId, metrics) });

        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        await runner.RunAsync(jobId, token.Object);

        notifier.Results.Should().HaveCount(1);
        var result = notifier.Results.Single();
        result.JobId.Should().Be(jobId);
        result.Outcome.Should().Be(PlatformJobRunOutcome.Succeeded);
        result.HasProblems.Should().BeTrue();
        result.Counters.Should().ContainKey("problem");
        result.Counters["problem"].Should().Be(1);
    }

    [Fact]
    public async Task WhenLockTimeout_SkippedOverlap_Notifies()
    {
        var jobId = "platform.schema.validate";

        var (runner, notifier, connection) = CreateRunner();

        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Throws(new DistributedLockTimeoutException("timeout"));

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        await runner.RunAsync(jobId, token.Object);

        notifier.Results.Should().HaveCount(1);
        var result = notifier.Results.Single();
        result.Outcome.Should().Be(PlatformJobRunOutcome.SkippedOverlap);
        result.Error.Should().BeOfType<NgbTimeoutException>();
        result.Error!.InnerException.Should().BeOfType<DistributedLockTimeoutException>();
    }

    [Fact]
    public async Task WhenNoImplementation_SkippedNoImplementation_Notifies()
    {
        var jobId = "platform.schema.validate";

        var (runner, notifier, connection) = CreateRunner();

        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        await runner.RunAsync(jobId, token.Object);

        notifier.Results.Should().HaveCount(1);
        notifier.Results.Single().Outcome.Should().Be(PlatformJobRunOutcome.SkippedNoImplementation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_without_a_trace_preserves_the_original_exception_and_job_outcome(bool timeout)
    {
        const string jobId = "platform.schema.validate";
        OperationCanceledException failure = timeout
            ? new TaskCanceledException("private", new TimeoutException())
            : new OperationCanceledException();
        var (runner, notifier, connection) = CreateRunner(
            jobsFactory: metrics => [new CancellingJob(jobId, metrics, failure)]);
        connection.Setup(item => item.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        Func<Task> run = () => runner.RunAsync(jobId, Mock.Of<IJobCancellationToken>());

        (await run.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(failure);
        notifier.Results.Should().ContainSingle().Which.Outcome.Should().Be(PlatformJobRunOutcome.Cancelled);
    }

    [Fact]
    public async Task Lost_lock_marks_the_job_as_an_error_while_preserving_cooperative_cancellation()
    {
        using var execution = new Activity("job.execute").Start();
        var lease = new Mock<IBackgroundJobExecutionLock>();
        lease.SetupGet(item => item.LockLostToken).Returns(new CancellationToken(canceled: true));
        var provider = new Mock<IBackgroundJobExecutionLockProvider>();
        provider.Setup(item => item.TryAcquireAsync(It.IsAny<BackgroundJobExecutionLockRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease.Object);
        const string jobId = "platform.schema.validate";
        var (runner, notifier, connection) = CreateRunner(
            metrics => [new SucceedingJob(jobId, metrics)],
            provider.Object);
        connection.Setup(item => item.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        Func<Task> run = () => runner.RunAsync(jobId, Mock.Of<IJobCancellationToken>());

        await run.Should().ThrowAsync<OperationCanceledException>();
        execution.Status.Should().Be(ActivityStatusCode.Error);
        execution.GetTagItem("outcome").Should().Be("Cancelled");
        notifier.Results.Should().ContainSingle().Which.Counters["execution_lock_lost"].Should().Be(1);
    }

    [Theory]
    [InlineData(false, "cancelled", ActivityStatusCode.Unset)]
    [InlineData(true, "timeout", ActivityStatusCode.Error)]
    public async Task WhenJobCancelled_NotifiesAndRethrows(bool timeout, string outcome, ActivityStatusCode status)
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Operations",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Add
        };
        ActivitySource.AddActivityListener(listener);
        using var ambient = new Activity("caller").Start();

        const string jobId = "platform.schema.validate";
        OperationCanceledException failure = timeout
            ? new TaskCanceledException("private", new TimeoutException())
            : new OperationCanceledException();
        var (runner, notifier, connection) = CreateRunner(
            jobsFactory: metrics => [new CancellingJob(jobId, metrics, failure)]);

        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        Func<Task> act = () => runner.RunAsync(jobId, token.Object);
        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.Should().BeSameAs(failure);

        notifier.Results.Should().ContainSingle().Which.Outcome.Should().Be(PlatformJobRunOutcome.Cancelled);
        var execution = stopped.Should().ContainSingle(span => span.OperationName == "job.execute").Which;
        var handler = stopped.Should().ContainSingle(span => span.OperationName == "job.handler").Which;
        handler.ParentSpanId.Should().Be(execution.SpanId);
        handler.GetTagItem("outcome").Should().Be(outcome);
        handler.Status.Should().Be(status);
        handler.StatusDescription.Should().BeNull();
        execution.GetTagItem("outcome").Should().Be("Cancelled");
        execution.Status.Should().Be(status);
        Activity.Current.Should().BeSameAs(ambient);
    }

    [Fact]
    public async Task WhenNotifierThrows_DoesNotFailSuccessfulRun()
    {
        var jobId = "platform.schema.validate";

        var logger = new RecordingLogger<PlatformHangfireJobRunner>();
        var metrics = new JobRunMetrics();
        var notifier = new RecordingPlatformJobNotifier(throwOnNotify: true);

        var services = new ServiceCollection();
        services.AddSingleton<IJobRunMetrics>(metrics);
        services.AddSingleton<IPlatformBackgroundJob>(new SucceedingButProblemJob(jobId, metrics));

        var sp = services.BuildServiceProvider();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();

        var connection = new Mock<IStorageConnection>(MockBehavior.Strict);
        connection.Setup(x => x.Dispose());
        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        var storage = new TestJobStorage(connection.Object);

        var runner = new PlatformHangfireJobRunner(
            scopeFactory,
            logger,
            notifier,
            storage,
            Options.Create(new PlatformHangfireOptions { DistributedLockTimeoutSeconds = 1 }));

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        await runner.RunAsync(jobId, token.Object);

        // The notifier throws, but it is best-effort: job run must still succeed.
        logger.Records.Should().Contain(x => x.Template  != null && x.Template.Contains("notification failed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WhenNotifierThrows_DoesNotMaskJobFailure()
    {
        var jobId = "platform.schema.validate";

        var logger = new RecordingLogger<PlatformHangfireJobRunner>();
        var metrics = new JobRunMetrics();
        var notifier = new RecordingPlatformJobNotifier(throwOnNotify: true);

        var services = new ServiceCollection();
        services.AddSingleton<IJobRunMetrics>(metrics);
        services.AddSingleton<IPlatformBackgroundJob>(new FailingJob(jobId, metrics));

        var sp = services.BuildServiceProvider();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();

        var connection = new Mock<IStorageConnection>(MockBehavior.Strict);
        connection.Setup(x => x.Dispose());
        connection
            .Setup(x => x.AcquireDistributedLock(It.IsAny<string>(), It.IsAny<TimeSpan>()))
            .Returns(new DummyDisposable());

        var storage = new TestJobStorage(connection.Object);

        var runner = new PlatformHangfireJobRunner(
            scopeFactory,
            logger,
            notifier,
            storage,
            Options.Create(new PlatformHangfireOptions { DistributedLockTimeoutSeconds = 1 }));

        var token = new Mock<IJobCancellationToken>();
        token.SetupGet(x => x.ShutdownToken).Returns(CancellationToken.None);

        var act = async () => await runner.RunAsync(jobId, token.Object);
        var ex = await act.Should().ThrowAsync<NgbUnexpectedException>();
        ex.Which.InnerException.Should().BeOfType<NullReferenceException>();

        // Notifier failure should be logged, but must not replace the original job exception.
        logger.Records.Should().Contain(x => x.Template != null && x.Template.Contains("notification failed", StringComparison.OrdinalIgnoreCase));
    }

    private static (PlatformHangfireJobRunner Runner, RecordingPlatformJobNotifier Notifier, Mock<IStorageConnection> ConnectionMock)
        CreateRunner(
            Func<IJobRunMetrics, IEnumerable<IPlatformBackgroundJob>>? jobsFactory = null,
            IBackgroundJobExecutionLockProvider? executionLocks = null)
    {
        var logger = new RecordingLogger<PlatformHangfireJobRunner>();
        var metrics = new JobRunMetrics();
        var notifier = new RecordingPlatformJobNotifier();

        var services = new ServiceCollection();
        services.AddSingleton<IJobRunMetrics>(metrics);
        if (executionLocks is not null)
            services.AddSingleton(executionLocks);

        if (jobsFactory is not null)
            foreach (var job in jobsFactory(metrics))
                services.AddSingleton<IPlatformBackgroundJob>(job);

        var sp = services.BuildServiceProvider();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();

        var connection = new Mock<IStorageConnection>(MockBehavior.Strict);
        connection.Setup(x => x.Dispose());

        var storage = new TestJobStorage(connection.Object);

        var runner = new PlatformHangfireJobRunner(
            scopeFactory,
            logger,
            notifier,
            storage,
            Options.Create(new PlatformHangfireOptions { DistributedLockTimeoutSeconds = 1 }));

        return (runner, notifier, connection);
    }

    private sealed class DummyDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class TestJobStorage(IStorageConnection connection) : JobStorage
    {
        public override IStorageConnection GetConnection() => connection;
        public override IMonitoringApi GetMonitoringApi() => new Mock<IMonitoringApi>().Object;
    }

    private sealed class SucceedingJob(string jobId, IJobRunMetrics metrics) : IPlatformBackgroundJob
    {
        public string JobId => jobId;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            metrics.Set("items_total", 1);
            metrics.Set("items_processed", 1);
            return Task.CompletedTask;
        }
    }

    private sealed class SucceedingButProblemJob(string jobId, IJobRunMetrics metrics) : IPlatformBackgroundJob
    {
        public string JobId => jobId;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            metrics.Set("items_total", 1);
            metrics.Set("items_processed", 1);

            // Success, but it still indicates a problem worth notifying on.
            metrics.Set("problem", 1);

            return Task.CompletedTask;
        }
    }

    private sealed class CancellingJob(
        string jobId,
        IJobRunMetrics metrics,
        OperationCanceledException failure) : IPlatformBackgroundJob
    {
        public string JobId => jobId;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            metrics.Set("items_total", 1);
            metrics.Increment("items_cancelled", 1);
            throw failure;
        }
    }

    private sealed class FailingJob(string jobId, IJobRunMetrics metrics) : IPlatformBackgroundJob
    {
        public string JobId => jobId;

        public Task RunAsync(CancellationToken cancellationToken)
        {
            metrics.Set("items_total", 1);
            metrics.Increment("items_failed", 1);
            throw new NullReferenceException("boom");
        }
    }
}
