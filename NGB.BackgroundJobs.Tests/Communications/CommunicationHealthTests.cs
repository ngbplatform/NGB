using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Moq;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.Tests.Observability;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Communications;

[Collection(JobTelemetryCollection.Name)]
public sealed class CommunicationHealthTests
{
    private const NotificationDeliveryChannel Email = NotificationDeliveryChannel.Email;
    private static readonly CommunicationProvider Sender = new(Email, "test", "private@example.test");
    private static readonly DeliveryHealth Empty = new((int)Email, 0, 0, 0, 0, 0, 0, 0, null);

    [Fact]
    public void An_unmapped_provider_state_violates_the_metrics_invariant()
    {
        var label = () => CommunicationWorkerSettings.MetricState((ProviderGateState)int.MaxValue);

        label.Should().Throw<NgbInvariantViolationException>();
    }

    [Fact]
    public void Provider_states_keep_the_existing_dashboard_labels()
    {
        CommunicationWorkerSettings.MetricState(ProviderGateState.Closed).Should().Be("closed");
        CommunicationWorkerSettings.MetricState(ProviderGateState.Open).Should().Be("open");
        CommunicationWorkerSettings.MetricState(ProviderGateState.HalfOpen).Should().Be("half_open");
        CommunicationWorkerSettings.MetricState(ProviderGateState.AuthenticationRequired).Should().Be("authentication_required");
    }

    [Theory]
    [InlineData("running", HealthStatus.Healthy, "Delivery running")]
    [InlineData("absent", HealthStatus.Healthy, "No optional provider")]
    [InlineData("stale", HealthStatus.Unhealthy, "Expired ownership")]
    [InlineData("overdue", HealthStatus.Unhealthy, "overdue")]
    [InlineData("limited", HealthStatus.Healthy, "Delivery running")]
    [InlineData("blocked", HealthStatus.Degraded, "original provider")]
    [InlineData("failed", HealthStatus.Degraded, "Delivery failed")]
    [InlineData("unknown", HealthStatus.Degraded, "Unconfirmed")]
    [InlineData("authentication", HealthStatus.Degraded, "Authentication required")]
    [InlineData("open", HealthStatus.Degraded, "provider unavailable")]
    public async Task Signals_queue_and_provider_conditions(string condition, HealthStatus status, string description)
    {
        var clock = new Clock();
        var providers = new CommunicationProviders(condition is "absent" or "blocked" ? [] : [Sender]);
        var limits = new DeliveryOptions { RateLimitPerMinute = condition == "limited" ? 1 : 0 };
        using var settings = new CommunicationWorkerSettings(new() { [Email] = limits }, providers, clock);
        if (condition == "authentication")
        {
            settings.Gates[Email].Complete(new(DeliveryStatus.RetryScheduled, "authentication_required", null, false, false)
            {
                ProviderOutcome = AttemptOutcome.AuthenticationRequired
            });
        }

        if (condition == "open")
        {
            for (var i = 0; i < 3; i++)
            {
                settings.Gates[Email].Complete(new(DeliveryStatus.RetryScheduled, "provider_unavailable", null, true, false)
                {
                    ProviderOutcome = AttemptOutcome.ProviderUnavailable
                });
            }
        }

        var row = condition switch
        {
            "stale" => Empty with { Stale = 1 },
            "overdue" or "limited" or "open" => Empty with
            {
                Ready = 1,
                OldestReady = clock.GetUtcNow().UtcDateTime.AddSeconds(-1860)
            },
            "blocked" => Empty with { Blocked = 1 },
            "failed" => Empty with { Failed = 1 },
            "unknown" => Empty with { Unknown = 1 },
            _ => Empty
        };
        var reader = new Reader();
        reader.Result.SetResult([row]);
        await using var services = new ServiceCollection().AddSingleton<ICommunicationHealthReader>(reader).BuildServiceProvider();
        using var health = new CommunicationHealth(services.GetRequiredService<IServiceScopeFactory>(), providers, settings, clock);

        await health.StartAsync(default);
        try
        {
            await WaitForSampleAsync(health);
            var result = await health.CheckHealthAsync(new HealthCheckContext());

            result.Status.Should().Be(status);
            result.Description.Should().Contain(description).And.NotContain(Sender.SenderKey);
        }
        finally
        {
            await health.StopAsync(default);
        }
    }

    [Fact]
    public async Task Stopped_worker_and_unavailable_monitor_have_distinct_deadlines()
    {
        var clock = new Clock();
        var providers = new CommunicationProviders([Sender]);
        var limits = new DeliveryOptions { TimeoutSeconds = 1, PollIntervalSeconds = 1 };
        using var settings = new CommunicationWorkerSettings(new() { [Email] = limits }, providers, clock);
        var reader = new Reader();
        reader.Result.SetException(new IOException("private@example.test"));
        await using var services = new ServiceCollection().AddSingleton<ICommunicationHealthReader>(reader).BuildServiceProvider();
        using var health = new CommunicationHealth(services.GetRequiredService<IServiceScopeFactory>(), providers, settings, clock);

        await health.StartAsync(default);
        try
        {
            await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Seconds = 92;
            health.Evaluate().Status.Should().Be(HealthStatus.Healthy);
            clock.Seconds++;
            health.Evaluate().Description.Should().Contain("worker stopped");
            settings.Gates[Email].Heartbeat();
            health.Evaluate().Status.Should().Be(HealthStatus.Healthy);
            clock.Seconds = 121;
            var result = health.Evaluate();
            result.Status.Should().Be(HealthStatus.Unhealthy);
            result.Description.Should().Be("Delivery monitor unavailable.");
            result.Exception.Should().BeNull();
        }
        finally
        {
            await health.StopAsync(default);
        }
    }

    [Fact]
    public async Task Observable_metrics_publish_zero_for_absent_channels_and_no_recipient_or_sender()
    {
        var clock = new Clock();
        var providers = new CommunicationProviders([Sender]);
        var depths = new Dictionary<(string, string), long>();
        var ages = new Dictionary<string, double>();
        var states = new List<string>();
        using var meter = new MeterListener();
        meter.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == DiagnosticSources.Communications &&
                instrument.Name is "ngb.communications.queue" or "ngb.communications.oldest" or "ngb.communications.provider")
                listener.EnableMeasurementEvents(instrument);
        };
        meter.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            var dimensions = tags.ToArray().ToDictionary();
            dimensions.Keys.Should().BeEquivalentTo(["channel", "state"]);
            depths[((string)dimensions["channel"]!, (string)dimensions["state"]!)] = value;
        });
        meter.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            var channel = tags.ToArray().Should().ContainSingle().Which;
            channel.Key.Should().Be("channel");
            ages[(string)channel.Value!] = value;
        });
        meter.SetMeasurementEventCallback<int>((_, _, tags, _) =>
        {
            var dimensions = tags.ToArray().ToDictionary();
            dimensions.Keys.Should().BeEquivalentTo(["channel", "state"]);
            states.Add((string)dimensions["state"]!);
        });
        meter.Start();

        using var settings = new CommunicationWorkerSettings(new()
        {
            [Email] = new DeliveryOptions(),
            [NotificationDeliveryChannel.Push] = new DeliveryOptions()
        }, providers, clock);
        var reader = new Reader();
        await using var services = new ServiceCollection().AddSingleton<ICommunicationHealthReader>(reader).BuildServiceProvider();
        using var health = new CommunicationHealth(services.GetRequiredService<IServiceScopeFactory>(), providers, settings, clock);
        await health.StartAsync(default);
        try
        {
            await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            meter.RecordObservableInstruments();
            depths.Should().HaveCount(10);
            depths.Values.Should().OnlyContain(x => x == 0);
            ages.Values.Should().Equal(0, 0);

            reader.Result.SetResult([new DeliveryHealth((int)Email, 2, 3, 4, 5, 6, 7, 8,
                clock.GetUtcNow().UtcDateTime.AddSeconds(-42))]);
            await WaitForSampleAsync(health);
            meter.RecordObservableInstruments();

            depths[("Email", "ready")].Should().Be(2);
            depths[("Email", "deferred")].Should().Be(3);
            depths[("Email", "processing")].Should().Be(4);
            depths[("Email", "blocked")].Should().Be(5);
            depths[("Email", "stale")].Should().Be(6);
            depths.Where(x => x.Key.Item1 == "Push").Should().HaveCount(5).And.OnlyContain(x => x.Value == 0);
            ages["Email"].Should().Be(42);
            ages["Push"].Should().Be(0);
            states.Should().Equal("closed", "closed");
        }
        finally
        {
            await health.StopAsync(default);
        }
    }

    [Fact]
    public async Task Next_tick_recovers_from_a_failed_initial_sample()
    {
        var clock = new SamplingClock();
        var providers = new CommunicationProviders([Sender]);
        using var settings = new CommunicationWorkerSettings(new() { [Email] = new() }, providers, clock);
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Mock<ICommunicationHealthReader>();
        reader.SetupSequence(x => x.ReadAsync(providers.Active, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                firstRead.TrySetResult();
                return Task.FromException<IReadOnlyList<DeliveryHealth>>(new IOException());
            })
            .ReturnsAsync([Empty]);
        await using var services = new ServiceCollection().AddSingleton(reader.Object).BuildServiceProvider();
        using var health = new CommunicationHealth(services.GetRequiredService<IServiceScopeFactory>(), providers, settings, clock);

        await health.StartAsync(default);
        try
        {
            await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
            health.Evaluate().Description.Should().Be("Waiting for initial delivery sample.");

            clock.Tick();
            await WaitForSampleAsync(health);

            health.Evaluate().Description.Should().Be("Delivery running.");
        }
        finally
        {
            await health.StopAsync(default);
        }
    }

    [Fact]
    public async Task Sampling_starts_immediately_coalesces_ticks_and_releases_the_timer_on_shutdown()
    {
        var clock = new SamplingClock();
        var providers = new CommunicationProviders([Sender]);
        using var settings = new CommunicationWorkerSettings(new() { [Email] = new() }, providers, clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource<IReadOnlyList<DeliveryHealth>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Mock<ICommunicationHealthReader>();
        reader.SetupSequence(x => x.ReadAsync(providers.Active, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                started.TrySetResult();
                return first.Task;
            })
            .Returns(() =>
            {
                second.TrySetResult();
                return Task.FromResult<IReadOnlyList<DeliveryHealth>>([Empty]);
            });
        await using var services = new ServiceCollection().AddSingleton(reader.Object).BuildServiceProvider();
        using var health = new CommunicationHealth(services.GetRequiredService<IServiceScopeFactory>(), providers, settings, clock);

        await health.StartAsync(default);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Schedule.Should().Be((TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)));
            clock.Tick();
            clock.Tick();
            second.Task.IsCompleted.Should().BeFalse();

            first.SetResult([Empty]);
            await second.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            first.TrySetResult([Empty]);
            await health.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        health.ExecuteTask!.IsCanceled.Should().BeTrue();
        clock.Timer.Verify(x => x.Dispose(), Times.Once);
        reader.Verify(x => x.ReadAsync(providers.Active, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private sealed class SamplingClock : TimeProvider
    {
        private Action? _tick;

        public Mock<ITimer> Timer { get; } = new();
        public (TimeSpan DueTime, TimeSpan Period) Schedule { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Schedule = (dueTime, period);
            _tick = () => callback(state);
            return Timer.Object;
        }

        public void Tick() => _tick!();
    }

    private static async Task WaitForSampleAsync(CommunicationHealth health)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (health.Evaluate().Description == "Waiting for initial delivery sample.")
            await Task.Delay(10, timeout.Token);
    }

    private sealed class Reader : ICommunicationHealthReader
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<DeliveryHealth>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<DeliveryHealth>> ReadAsync(
            IReadOnlyCollection<CommunicationProvider> providers,
            DateTime now,
            CancellationToken ct)
        {
            Started.TrySetResult();
            return Result.Task.WaitAsync(ct);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public int Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }
}
