using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using NGB.Communications.Delivery;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Tools.Diagnostics;

namespace NGB.BackgroundJobs.Communications;

internal sealed class CommunicationHealth(
    IServiceScopeFactory scopes,
    CommunicationProviders providers,
    CommunicationWorkerSettings settings,
    TimeProvider clock) : BackgroundService, IHealthCheck
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SampleTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HeartbeatGrace = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MaxReadyAge = TimeSpan.FromMinutes(30);

    private readonly Meter _meter = new(DiagnosticSources.Communications);
    private readonly long _started = clock.GetTimestamp();
    private volatile Snapshot? _snapshot;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _meter.CreateObservableGauge(DiagnosticInstruments.CommunicationsQueue, Depth);
        _meter.CreateObservableGauge(DiagnosticInstruments.CommunicationsOldest, Age, DiagnosticInstruments.Seconds);
        using var timer = new PeriodicTimer(SampleInterval, clock);

        // Only this method can dispose the timer, so cancellation ends the loop.
        while (true)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var reader = scope.ServiceProvider.GetRequiredService<ICommunicationHealthReader>();
                var rows = await reader.ReadAsync(providers.Active, clock.GetUtcNow().UtcDateTime, stoppingToken);
                _snapshot = new Snapshot(clock.GetTimestamp(), rows);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                // Keep the last good sample. Staleness drives health without leaking SQL diagnostics.
            }

            await timer.WaitForNextTickAsync(stoppingToken);
        }
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(Evaluate());

    internal HealthCheckResult Evaluate()
    {
        var sample = _snapshot;
        if (clock.GetElapsedTime(sample?.Timestamp ?? _started) > SampleTimeout)
            return HealthCheckResult.Unhealthy("Delivery monitor unavailable.");

        foreach (var (channel, gate) in settings.Gates)
        {
            var limits = settings.Channels[channel];
            if (gate.Idle > TimeSpan.FromSeconds(limits.TimeoutSeconds + limits.PollIntervalSeconds) + HeartbeatGrace)
                return HealthCheckResult.Unhealthy("Delivery worker stopped responding.");
        }

        if (sample is null)
            return HealthCheckResult.Healthy("Waiting for initial delivery sample.");

        foreach (var row in sample.Rows)
        {
            if (row.Stale > 0)
                return HealthCheckResult.Unhealthy("Expired ownership or missing queue entry.");

            var channel = (NotificationDeliveryChannel)row.Channel;
            var rate = settings.Channels[channel].RateLimitPerMinute;
            var allowance = rate == 0 ? 0 : (double)row.Ready * TimeSpan.SecondsPerMinute / rate;

            if (row.OldestReady is { } due
                && (clock.GetUtcNow().UtcDateTime - due).TotalSeconds > MaxReadyAge.TotalSeconds + allowance
                && settings.Gates[channel].State == ProviderGateState.Closed)
            {
                return HealthCheckResult.Unhealthy("Delivery queue is overdue.");
            }
        }

        if (settings.Gates.Values.Any(gate => gate.State == ProviderGateState.AuthenticationRequired))
            return HealthCheckResult.Degraded("Authentication required. Reconfigure the provider and restart the worker.");

        if (settings.Gates.Values.Any(gate => gate.State != ProviderGateState.Closed))
            return HealthCheckResult.Degraded("Delivery provider unavailable.");

        if (sample.Rows.Any(row => row.Blocked > 0))
            return HealthCheckResult.Degraded("Queued deliveries need their original provider or sender.");

        if (sample.Rows.Any(row => row.Unknown > 0))
            return HealthCheckResult.Degraded($"Unconfirmed delivery in the last {DeliveryHealth.RecentFailureWindowMinutes} minutes.");

        if (sample.Rows.Any(row => row.Failed > 0))
            return HealthCheckResult.Degraded($"Delivery failed in the last {DeliveryHealth.RecentFailureWindowMinutes} minutes.");

        return HealthCheckResult.Healthy(providers.Active.Count == 0
            ? "No optional provider configured."
            : "Delivery running.");
    }

    private IEnumerable<Measurement<long>> Depth()
    {
        var rows = _snapshot?.Rows ?? [];
        foreach (var channel in settings.Channels.Keys)
        {
            var row = rows.FirstOrDefault(x => x.Channel == (int)channel);
            var tag = new KeyValuePair<string, object?>(DiagnosticMetricTags.Channel, channel.ToString());

            yield return new(row?.Ready ?? 0, tag, new(DiagnosticMetricTags.State, "ready"));
            yield return new(row?.Deferred ?? 0, tag, new(DiagnosticMetricTags.State, "deferred"));
            yield return new(row?.Processing ?? 0, tag, new(DiagnosticMetricTags.State, "processing"));
            yield return new(row?.Blocked ?? 0, tag, new(DiagnosticMetricTags.State, "blocked"));
            yield return new(row?.Stale ?? 0, tag, new(DiagnosticMetricTags.State, "stale"));
        }
    }

    private IEnumerable<Measurement<double>> Age()
    {
        var rows = _snapshot?.Rows ?? [];
        foreach (var channel in settings.Channels.Keys)
        {
            var due = rows.FirstOrDefault(row => row.Channel == (int)channel)?.OldestReady;
            var age = due.HasValue ? (clock.GetUtcNow().UtcDateTime - due.Value).TotalSeconds : 0;

            yield return new(Math.Max(0, age), new KeyValuePair<string, object?>(DiagnosticMetricTags.Channel, channel.ToString()));
        }
    }

    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }

    private sealed record Snapshot(long Timestamp, IReadOnlyList<DeliveryHealth> Rows);
}
