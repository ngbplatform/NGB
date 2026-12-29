using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Diagnostics;

namespace NGB.BackgroundJobs.Communications;

internal sealed class CommunicationWorker(
    IServiceScopeFactory scopes,
    CommunicationProviders providers,
    CommunicationWorkerSettings settings,
    IEnumerable<CommunicationConfigurationIssue> issues,
    TimeProvider clock,
    ILogger<CommunicationWorker> logger)
    : BackgroundService
{
    private const int MaxFinalizeAttempts = 4;
    private static readonly TimeSpan FinalizeTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan InitialFinalizeDelay = TimeSpan.FromMilliseconds(100);

    private static readonly Meter Metrics = new(DiagnosticSources.Communications);
    private static readonly Counter<long> Outcomes =
        Metrics.CreateCounter<long>(DiagnosticInstruments.CommunicationsOutcomes);
    private static readonly Histogram<double> Duration =
        Metrics.CreateHistogram<double>(DiagnosticInstruments.CommunicationsDuration, DiagnosticInstruments.Seconds);
    private static readonly UpDownCounter<long> Active =
        Metrics.CreateUpDownCounter<long>(DiagnosticInstruments.CommunicationsActive);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var issue in issues)
        {
            logger.LogWarning("Communication channel {Channel} unavailable ({Reason})", issue.Channel, issue.Reason);
        }

        return Task.WhenAll(providers.Active.Select(provider => RunAsync(provider, stoppingToken)));
    }

    private async Task RunAsync(CommunicationProvider provider, CancellationToken ct)
    {
        var channel = provider.Channel;
        var options = settings.Channels[channel];
        var gate = settings.Gates[channel];
        var consumer = CommunicationProviders.Consumer(channel);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var count = await ProcessBatchAsync(provider, consumer, options, gate, ct);
                if (count == options.BatchSize)
                    continue;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                logger.LogError("Communication batch failed for {Channel}", channel);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), clock, ct);
        }
    }

    private async Task<int> ProcessBatchAsync(
        CommunicationProvider provider,
        string consumer,
        DeliveryOptions options,
        ProviderGate gate,
        CancellationToken ct)
    {
        var lanes = new List<AsyncServiceScope>();
        var processed = 0;

        try
        {
            while (processed < options.BatchSize && !ct.IsCancellationRequested)
            {
                gate.Heartbeat();
                var limit = gate.Capacity(Math.Min(options.Parallelism, options.BatchSize - processed));
                if (limit == 0)
                    break;

                var claims = await InTransactionAsync((repository, token) =>
                    repository.ClaimAsync(provider, consumer, limit, clock.GetUtcNow().UtcDateTime, token), ct);

                while (lanes.Count < claims.Count)
                {
                    lanes.Add(scopes.CreateAsyncScope());
                }

                await Task.WhenAll(claims.Select((claim, index) => ProcessAsync(
                    lanes[index].ServiceProvider,
                    claim,
                    consumer,
                    provider.Channel,
                    options,
                    gate,
                    ct)));

                processed += claims.Count;
                if (claims.Count < limit)
                    break;
            }
        }
        finally
        {
            foreach (var lane in lanes)
            {
                await lane.DisposeAsync();
            }
        }

        return processed;
    }

    private async Task ProcessAsync(
        IServiceProvider services,
        DeliveryClaim claim,
        string consumer,
        NotificationDeliveryChannel channel,
        DeliveryOptions options,
        ProviderGate gate,
        CancellationToken ct)
    {
        var started = clock.GetTimestamp();
        var linked = ActivityContext.TryParse(claim.TraceParent, null, true, out var producer);
        using var activity = CommunicationDiagnostics.Activities.StartActivity(
            DiagnosticOperations.CommunicationDispatch,
            ActivityKind.Consumer,
            default(ActivityContext),
            links: linked ? [new ActivityLink(producer)] : null);
        activity?.SetTag(DiagnosticAttributes.CommunicationChannel, channel.ToString());
        var tag = new KeyValuePair<string, object?>(DiagnosticMetricTags.Channel, channel.ToString());
        Active.Add(1, tag);
        DeliveryResult? result = null;
        gate.Start();
        var markerRequested = false;
        var ownershipLost = false;
        try
        {
            var dispatch = services.GetRequiredService<CommunicationDispatch>();
            result = await dispatch.SendAsync(
                claim,
                channel,
                options,
                async token =>
                {
                    markerRequested = true;
                    var startedTransmission = await InTransactionAsync((repository, inner) =>
                        repository.BeginTransmissionAsync(claim, consumer, clock.GetUtcNow().UtcDateTime, inner), token);
                    ownershipLost = !startedTransmission;
                    return startedTransmission;
                },
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !markerRequested)
        {
            result = new(
                DeliveryStatus.RetryScheduled,
                DeliveryReasonCodes.Stopping,
                clock.GetUtcNow().UtcDateTime,
                false,
                false);
        }
        catch
        {
            // A failed marker commit may already be durable. Recovery must read the phase before proceeding.
            logger.LogError("Communication dispatch interrupted for {Channel} {EventId}", channel, claim.EventId);
            return;
        }
        finally
        {
            gate.Complete(result);
            Active.Add(-1, tag);
            Duration.Record(clock.GetElapsedTime(started).TotalSeconds, tag);
        }

        if (ownershipLost)
            return;

        if (result.ProviderOutcome == AttemptOutcome.AuthenticationRequired)
            logger.LogError("Communication provider paused for {Channel} until credentials are reconfigured", channel);

        using var deadline = new CancellationTokenSource(FinalizeTimeout, clock);
        for (var attempt = 0; attempt < MaxFinalizeAttempts; attempt++)
        {
            try
            {
                using var finalize = CommunicationDiagnostics.Activities.StartActivity(DiagnosticOperations.CommunicationFinalize);
                var saved = await InTransactionAsync((repository, token) =>
                    repository.FinishAsync(claim, consumer, result, clock.GetUtcNow().UtcDateTime, token), deadline.Token);
                if (saved)
                    Outcomes.Add(1, tag, new(DiagnosticMetricTags.Status, result.Status.ToString()));

                return;
            }
            catch
            {
                if (attempt == MaxFinalizeAttempts - 1 || deadline.IsCancellationRequested)
                {
                    logger.LogError("Communication result persistence failed for {Channel} {EventId}", channel, claim.EventId);
                    return;
                }

                await Task.Delay(InitialFinalizeDelay * (1 << attempt), clock, deadline.Token);
            }
        }
    }

    private async Task<T> InTransactionAsync<T>(
        Func<IDeliveryRepository, CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IDeliveryRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        return await uow.ExecuteInUowTransactionAsync(token => action(repository, token), ct);
    }
}
