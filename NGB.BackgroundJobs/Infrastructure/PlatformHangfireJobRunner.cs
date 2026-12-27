using System.Diagnostics;
using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NGB.BackgroundJobs.Contracts;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.BackgroundJobs.Observability;
using NGB.Persistence.BackgroundJobs;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using NGB.Tools.Extensions;

namespace NGB.BackgroundJobs.Infrastructure;

public sealed class PlatformHangfireJobRunner(
    IServiceScopeFactory scopeFactory,
    ILogger<PlatformHangfireJobRunner> logger,
    IPlatformJobNotifier notifier,
    JobStorage jobStorage,
    IOptions<PlatformHangfireOptions> options,
    TimeProvider? timeProvider = null)
{
    private readonly PlatformHangfireOptions _opts = options.Value;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private static PlatformJobRunOutcome ParseOutcome(string outcome)
    {
        return outcome switch
        {
            DiagnosticJobOutcomes.Succeeded => PlatformJobRunOutcome.Succeeded,
            DiagnosticJobOutcomes.Cancelled => PlatformJobRunOutcome.Cancelled,
            _ => PlatformJobRunOutcome.Failed
        };
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(string jobId, IJobCancellationToken cancellationToken)
    {
        using var root = Activity.Current?.OperationName == DiagnosticOperations.JobExecute
            ? null
            : NgbTrace.StartConsumer(DiagnosticOperations.JobExecute, null);

        var runId = Guid.CreateVersion7().ToString("N");
        var started = Stopwatch.GetTimestamp();
        JobTelemetry.AttachRun(Activity.Current, runId);

        var outcome = DiagnosticJobOutcomes.Failed;
        try
        {
            outcome = await RunCoreAsync(jobId, runId, cancellationToken);
        }
        catch (OperationCanceledException error)
        {
            outcome = DiagnosticJobOutcomes.Cancelled;
            if (error.InnerException is TimeoutException)
                Activity.Current?.SetStatus(ActivityStatusCode.Error);

            throw;
        }
        finally
        {
            JobTelemetry.Record(outcome, started);
        }
    }

    private async Task<string> RunCoreAsync(string jobId, string runId, IJobCancellationToken cancellationToken)
    {
        using var scopeForContext = logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = jobId,
            ["RunId"] = runId
        });

        // Prevent overlap for the same JobId across all Hangfire servers.
        // If a previous run is still executing, this scheduled run is skipped.
        var lockResource = $"ngb:bgjob:{jobId}";

        using var connection = jobStorage.GetConnection();

        IDisposable jobLock;
        try
        {
            var timeoutSeconds = _opts.DistributedLockTimeoutSeconds;
            if (timeoutSeconds <= 0)
                timeoutSeconds = 1;

            using var measurement = NgbTrace.Measure(DiagnosticOperations.JobLock);
            try
            {
                jobLock = connection.AcquireDistributedLock(lockResource, TimeSpan.FromSeconds(timeoutSeconds));
            }
            catch (Exception error)
            {
                // This synchronous lock accepts no token. Hangfire's JobCancellationToken.Null is null.
                NgbTrace.RecordFailure(measurement.Span, error, CancellationToken.None);
                throw;
            }
        }
        catch (DistributedLockTimeoutException ex)
        {
            await NotifyOverlapAsync(jobId, runId, lockResource, ex, "hangfire.distributed_lock.timeout");
            return DiagnosticJobOutcomes.SkippedOverlap;
        }

        using (jobLock)
        {
            // Some scoped services (e.g. PostgresUnitOfWork) may implement IAsyncDisposable only.
            // Disposing a regular IServiceScope would call Dispose() and fail.
            await using var scope = scopeFactory.CreateAsyncScope();
            var executionLocks = scope.ServiceProvider.GetService<IBackgroundJobExecutionLockProvider>();
            await using var executionLock = executionLocks is null
                ? null
                : await AcquireExecutionLockAsync(executionLocks, lockResource, cancellationToken.ShutdownToken);

            if (executionLocks is not null && executionLock is null)
            {
                await NotifyOverlapAsync(
                    jobId, 
                    runId,
                    lockResource,
                    new TimeoutException("The previous job run still holds its execution lock."),
                    "execution_lock.timeout");

                return DiagnosticJobOutcomes.SkippedOverlap;
            }

            var metrics = scope.ServiceProvider.GetRequiredService<IJobRunMetrics>();
            var jobs = scope.ServiceProvider.GetServices<IPlatformBackgroundJob>();

            var job = jobs.FirstOrDefault(x => string.Equals(x.JobId, jobId, StringComparison.Ordinal));
            if (job is null)
            {
                logger.LogWarning("NGB.BackgroundJobs: no job implementation registered for JobId={JobId}.", jobId);

                metrics.Increment("skipped_no_implementation");
                var counters = JobRunMetrics.Finish(metrics);
                logger.LogWarning(
                    "NGB.BackgroundJobs: JobRunSummary JobId={JobId} RunId={RunId} Outcome={Outcome} DurationMs={DurationMs} Counters={Counters}",
                    jobId,
                    runId,
                    DiagnosticJobOutcomes.SkippedNoImplementation,
                    0,
                    counters);

                var now = _timeProvider.GetUtcNowDateTime();
                await NotifyIfProblemAsync(
                    logger,
                    notifier,
                    new PlatformJobRunResult(
                        jobId,
                        runId,
                        PlatformJobRunOutcome.SkippedNoImplementation,
                        now,
                        now,
                        0,
                        counters,
                        Error: null));
                return DiagnosticJobOutcomes.SkippedNoImplementation;
            }

            using var executionCancellation = executionLock is null
                ? null
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken.ShutdownToken, executionLock.LockLostToken);
            var executionToken = executionCancellation?.Token ?? cancellationToken.ShutdownToken;

            var startedUtc = _timeProvider.GetUtcNowDateTime();
            logger.LogInformation("NGB.BackgroundJobs: starting JobId={JobId} at {StartedUtc:o}.", jobId, startedUtc);

            var outcome = DiagnosticJobOutcomes.Succeeded;
            Exception? error = null;
            var finishedUtc = startedUtc;

            try
            {
                executionToken.ThrowIfCancellationRequested();

                await RunHandlerAsync(job, executionToken);

                executionToken.ThrowIfCancellationRequested();
                finishedUtc = _timeProvider.GetUtcNowDateTime();

                logger.LogInformation(
                    "NGB.BackgroundJobs: finished JobId={JobId} at {FinishedUtc:o} (durationMs={DurationMs}).",
                    jobId,
                    finishedUtc,
                    (finishedUtc - startedUtc).TotalMilliseconds);
            }
            catch (OperationCanceledException)
            {
                outcome = DiagnosticJobOutcomes.Cancelled;
                finishedUtc = _timeProvider.GetUtcNowDateTime();

                if (executionLock?.LockLostToken.IsCancellationRequested == true)
                {
                    // Losing ownership is an operational failure even though the handler stops cooperatively.
                    Activity.Current?.SetStatus(ActivityStatusCode.Error);
                    metrics.Increment("execution_lock_lost");
                    logger.LogError(DiagnosticEvents.JobLockLost, jobId);
                }
                else
                {
                    logger.LogWarning("NGB.BackgroundJobs: cancelled JobId={JobId}.", jobId);
                }

                throw;
            }
            catch (Exception ex)
            {
                outcome = DiagnosticJobOutcomes.Failed;
                error = NgbExceptionPolicy.Apply(
                    ex,
                    operation: jobId,
                    additionalContext: new Dictionary<string, object?>
                    {
                        ["runId"] = runId
                    });
                finishedUtc = _timeProvider.GetUtcNowDateTime();
                logger.LogError(error, "NGB.BackgroundJobs: failed JobId={JobId}.", jobId);

                throw error;
            }
            finally
            {
                var durationMs = (finishedUtc - startedUtc).TotalMilliseconds;
                if (durationMs < 0)
                    durationMs = 0;

                var counters = JobRunMetrics.Finish(metrics);

                if (string.Equals(outcome, DiagnosticJobOutcomes.Failed, StringComparison.Ordinal))
                {
                    logger.LogError(
                        error,
                        "NGB.BackgroundJobs: JobRunSummary JobId={JobId} RunId={RunId} Outcome={Outcome} StartedUtc={StartedUtc:o} FinishedUtc={FinishedUtc:o} DurationMs={DurationMs} Counters={Counters}",
                        jobId,
                        runId,
                        outcome,
                        startedUtc,
                        finishedUtc,
                        durationMs,
                        counters);
                }
                else if (string.Equals(outcome, DiagnosticJobOutcomes.Cancelled, StringComparison.Ordinal))
                {
                    logger.LogWarning(
                        "NGB.BackgroundJobs: JobRunSummary JobId={JobId} RunId={RunId} Outcome={Outcome} StartedUtc={StartedUtc:o} FinishedUtc={FinishedUtc:o} DurationMs={DurationMs} Counters={Counters}",
                        jobId,
                        runId,
                        outcome,
                        startedUtc,
                        finishedUtc,
                        durationMs,
                        counters);
                }
                else
                {
                    logger.LogInformation(
                        "NGB.BackgroundJobs: JobRunSummary JobId={JobId} RunId={RunId} Outcome={Outcome} StartedUtc={StartedUtc:o} FinishedUtc={FinishedUtc:o} DurationMs={DurationMs} Counters={Counters}",
                        jobId,
                        runId,
                        outcome,
                        startedUtc,
                        finishedUtc,
                        durationMs,
                        counters);
                }

                // The platform does not send emails/Slack/etc. This hook allows a vertical application to do so.
                // We do NOT fail the job if the notifier fails; we only log the error.
                var result = new PlatformJobRunResult(
                    jobId,
                    runId,
                    ParseOutcome(outcome),
                    startedUtc,
                    finishedUtc,
                    (long)durationMs,
                    counters,
                    error);

                await NotifyIfProblemAsync(logger, notifier, result);
            }
        }

        // Success includes releasing the execution lock and disposing the scoped services.
        return DiagnosticJobOutcomes.Succeeded;
    }

    private static async Task RunHandlerAsync(IPlatformBackgroundJob job, CancellationToken executionToken)
    {
        using var handler = NgbTrace.Begin(DiagnosticOperations.JobHandler);
        try
        {
            await job.RunAsync(executionToken);
        }
        catch (OperationCanceledException error) when (error.InnerException is not TimeoutException)
        {
            // A job may cancel itself without requesting shutdown of the worker.
            handler.Span?.SetTag(DiagnosticAttributes.Outcome, DiagnosticOutcomes.Cancelled);
            throw;
        }
        catch (Exception error)
        {
            NgbTrace.RecordFailure(handler.Span, error, CancellationToken.None);
            throw;
        }
    }

    private Task<IBackgroundJobExecutionLock?> AcquireExecutionLockAsync(
        IBackgroundJobExecutionLockProvider provider,
        string resource,
        CancellationToken ct)
    {
        var request = new BackgroundJobExecutionLockRequest(
            _opts.ConnectionString,
            _opts.StorageNamespace,
            resource,
            TimeSpan.FromSeconds(Math.Max(1, _opts.DistributedLockTimeoutSeconds)));

        return NgbTrace.MeasureAsync(
            DiagnosticOperations.JobExecutionLock,
            (provider, request),
            static (state, token) => state.provider.TryAcquireAsync(state.request, token),
            ct);
    }

    private async Task NotifyOverlapAsync(
        string jobId,
        string runId,
        string lockResource,
        Exception ex,
        string reason)
    {
        var timeoutSeconds = _opts.DistributedLockTimeoutSeconds;
        if (timeoutSeconds <= 0)
            timeoutSeconds = 1;

        // Keep skip-on-overlap semantics, but do not leak Hangfire-specific exception types to
        // the platform surface (notifier/telemetry). Treat it as a timeout.
        var timeoutEx = new NgbTimeoutException(
            operation: jobId,
            innerException: ex,
            additionalContext: new Dictionary<string, object?>
            {
                ["lockResource"] = lockResource,
                ["timeoutSeconds"] = timeoutSeconds,
                ["reason"] = reason
            });

        logger.LogInformation(
            "NGB.BackgroundJobs: skipped JobId={JobId} because the previous run is still executing (lock={LockResource}).",
            jobId,
            lockResource);

        var now = _timeProvider.GetUtcNowDateTime();

        logger.LogInformation(
            "NGB.BackgroundJobs: JobRunSummary JobId={JobId} RunId={RunId} Outcome={Outcome} DurationMs={DurationMs} Counters={Counters}",
            jobId,
            runId,
            DiagnosticJobOutcomes.SkippedOverlap,
            0,
            new Dictionary<string, long> { ["skipped_overlap"] = 1 });

        await NotifyIfProblemAsync(
            logger,
            notifier,
            new PlatformJobRunResult(
                jobId,
                runId,
                PlatformJobRunOutcome.SkippedOverlap,
                now,
                now,
                0,
                new Dictionary<string, long> { ["skipped_overlap"] = 1 },
                Error: timeoutEx));
    }

    private static async Task NotifyIfProblemAsync(
        ILogger logger,
        IPlatformJobNotifier notifier,
        PlatformJobRunResult result)
    {
        if (!result.HasProblems)
            return;

        try
        {
            await notifier.NotifyAsync(result, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Best-effort: never fail a job because the notification channel is down.
            JobTelemetry.NotificationFailed();
            logger.LogError(
                ex,
                DiagnosticEvents.JobNotificationFailure,
                result.JobId,
                result.RunId,
                result.Outcome);
        }
    }
}
