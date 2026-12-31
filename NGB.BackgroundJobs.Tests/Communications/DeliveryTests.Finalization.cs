using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.Tests.TestDoubles;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed partial class DeliveryTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 4)]
    public async Task Finalization_retries_only_persistence_with_bounded_backoff(int failures, int attempts)
    {
        var run = await RunFinalizationAsync(failures);

        run.Results.Should().HaveCount(attempts).And.OnlyContain(result => result.Status == DeliveryStatus.Accepted);
        run.Clock.Deadline.Should().Be(TimeSpan.FromSeconds(15));
        var delays = new[] { 100, 200, 400 }.Take(attempts - 1);
        run.Clock.Delays.Should().Equal(delays.Select(ms => TimeSpan.FromMilliseconds(ms)));

        if (failures == attempts)
            run.Errors.Should().ContainSingle().Which.Message.Should().Contain("result persistence failed");
        else
            run.Errors.Should().BeEmpty();
    }

    [Fact]
    public async Task Expired_finalization_deadline_stops_retries_without_another_delay()
    {
        var run = await RunFinalizationAsync(expireDeadline: true);

        run.Results.Should().ContainSingle();
        run.Clock.Delays.Should().BeEmpty();
        run.Errors.Should().ContainSingle().Which.Message.Should().Contain("result persistence failed");
    }

    [Fact]
    public async Task Authentication_failure_is_persisted_once_and_pauses_delivery()
    {
        var run = await RunFinalizationAsync(outcome: AttemptOutcome.AuthenticationRequired);

        var result = run.Results.Should().ContainSingle().Which;
        result.Status.Should().Be(DeliveryStatus.RetryScheduled);
        result.CountAttempt.Should().BeFalse();
        run.GateState.Should().Be(ProviderGateState.AuthenticationRequired);
        run.Errors.Should().ContainSingle().Which.Message.Should().Contain("provider paused");
    }

    private static async Task<FinalizationRun> RunFinalizationAsync(
        int failures = 0,
        bool expireDeadline = false,
        AttemptOutcome outcome = AttemptOutcome.Accepted)
    {
        var channel = NotificationDeliveryChannel.Sms;
        var provider = new CommunicationProvider(channel, "example", "sender");
        var providers = new CommunicationProviders([provider]);
        var options = new DeliveryOptions { BatchSize = 2, Parallelism = 2 };
        var clock = new FinalizationClock(TimeSpan.FromSeconds(options.PollIntervalSeconds));
        using var settings = new CommunicationWorkerSettings(new() { [channel] = options }, providers, clock);
        var claim = new DeliveryClaim
        {
            ValidEvent = true,
            TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
            SenderKey = "sender",
            Address = "+12025550123",
            Subject = "Subject",
            BodyText = "Text"
        };
        var results = new List<DeliveryResult>();
        var repository = new Mock<IDeliveryRepository>(MockBehavior.Strict);
        repository.Setup(x => x.ClaimAsync(provider, "communications.sms", 2, It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([claim]);
        repository.Setup(x => x.BeginTransmissionAsync(claim, "communications.sms", It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        repository.Setup(x => x.FinishAsync(claim, "communications.sms", It.IsAny<DeliveryResult>(),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns((DeliveryClaim _, string _, DeliveryResult result, DateTime _, CancellationToken token) =>
            {
                results.Add(result);
                if (expireDeadline)
                    clock.ExpireDeadline();

                token.ThrowIfCancellationRequested();
                if (results.Count <= failures)
                    throw new IOException("Result persistence failed.");

                return Task.FromResult(true);
            });
        var sender = new Mock<ISmsSender>();
        sender.Setup(x => x.SendAsync(It.IsAny<SmsMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommunicationAttempt(outcome, "provider"));
        var logger = new RecordingLogger<CommunicationWorker>();
        await using var services = new ServiceCollection()
            .AddSingleton(repository.Object)
            .AddSingleton(Mock.Of<IUnitOfWork>())
            .AddSingleton(sender.Object)
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton(new DeliveryPolicy(clock, new Random(1)))
            .AddScoped<CommunicationDispatch>()
            .BuildServiceProvider();
        using var worker = new CommunicationWorker(services.GetRequiredService<IServiceScopeFactory>(),
            providers, settings, [], clock, logger);

        await worker.StartAsync(default);
        try
        {
            await clock.Polling.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
        }

        repository.Verify(x => x.BeginTransmissionAsync(claim, "communications.sms", It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Once);
        sender.Verify(x => x.SendAsync(It.IsAny<SmsMessage>(), It.IsAny<CancellationToken>()), Times.Once);

        var errors = logger.Records.Where(x => x.Level == LogLevel.Error).ToArray();
        return new FinalizationRun(clock, results, settings.Gates[channel].State, errors);
    }

    private sealed record FinalizationRun(
        FinalizationClock Clock,
        IReadOnlyList<DeliveryResult> Results,
        ProviderGateState GateState,
        IReadOnlyList<LogRecord> Errors);

    private sealed class FinalizationClock(TimeSpan pollInterval) : TimeProvider
    {
        private Action? _expireDeadline;

        public TimeSpan Deadline { get; private set; }
        public List<TimeSpan> Delays { get; } = [];
        public TaskCompletionSource Polling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (_expireDeadline is null)
            {
                Deadline = dueTime;
                _expireDeadline = () => callback(state);
                return Mock.Of<ITimer>();
            }

            if (dueTime == pollInterval)
            {
                Polling.TrySetResult();
                return Mock.Of<ITimer>();
            }

            Delays.Add(dueTime);
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }

        public void ExpireDeadline() => _expireDeadline!();
    }
}
