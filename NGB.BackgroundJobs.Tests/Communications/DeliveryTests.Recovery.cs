using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NGB.BackgroundJobs.Communications;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed partial class DeliveryTests
{
    [Fact]
    public void Interrupted_probe_waits_another_full_window_before_recovery()
    {
        var clock = new Clock();
        var gate = new ProviderGate(new(), clock);
        for (var index = 0; index < 3; index++)
        {
            gate.Start();
            gate.Complete(Unavailable);
        }

        clock.Advance(60);
        gate.Start();
        gate.Complete(null);
        gate.State.Should().Be(ProviderGateState.Open);
        clock.Advance(59);
        gate.Capacity(2).Should().Be(0);
        clock.Advance(1);
        gate.Capacity(2).Should().Be(1);
    }

    [Fact]
    public void Provider_identifiers_must_be_bounded_and_safe_to_persist()
    {
        var policy = new DeliveryPolicy(new Clock(), new Random(1));
        var attempt = new CommunicationAttempt(AttemptOutcome.Accepted, "accepted");
        foreach (var invalid in new[] { "", new string('x', 129), "user@example.test" })
        {
            policy.Resolve(Claim(0), attempt with { ProviderId = invalid }, new()).ProviderId.Should().BeNull();
        }

        var id = "a-3_b.".PadRight(128, 'x');
        policy.Resolve(Claim(0), attempt with { ProviderId = id }, new()).ProviderId.Should().Be(id);
    }

    [Theory]
    [InlineData(NotificationDeliveryChannel.InApp)]
    [InlineData((NotificationDeliveryChannel)int.MaxValue)]
    public async Task Dispatch_rejects_non_external_channels_before_marking_transmission(NotificationDeliveryChannel channel)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var clock = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(clock, new Random(1)), clock);
        var beginTransmission = new Mock<Func<CancellationToken, Task<bool>>>();

        var error = await Assert.ThrowsAsync<NgbArgumentOutOfRangeException>(() =>
            dispatch.SendAsync(Claim(0), channel, new(), beginTransmission.Object, default));

        error.ActualValue.Should().Be(channel);
        beginTransmission.Verify(x => x(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(false, false, DeliveryReasonCodes.InvalidDispatch)]
    [InlineData(true, true, DeliveryReasonCodes.InvalidDispatch)]
    [InlineData(true, false, DeliveryReasonCodes.AttachmentsUnsupported)]
    public async Task Invalid_events_and_unsupported_files_are_rejected_before_transmission(
        bool valid, bool terminal, string expected)
    {
        var claim = new DeliveryClaim
        {
            ValidEvent = valid,
            Terminal = terminal,
            SenderKey = "sender",
            Address = "recipient",
            Subject = "Subject",
            BodyText = "Body",
            Files = [new("key", false, "file.txt", "text/plain", 1, null)]
        };
        await using var services = new ServiceCollection().BuildServiceProvider();
        var clock = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(clock, new Random(1)), clock);

        var result = await dispatch.SendAsync(claim, NotificationDeliveryChannel.InApp, new(),
            _ => throw new InvalidOperationException(), default);

        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ReasonCode.Should().Be(expected);
        result.CountAttempt.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task Missing_push_metadata_is_an_empty_dictionary(string? metadata)
    {
        var sender = new Mock<IPushNotificationSender>();
        sender.Setup(x => x.SendAsync(It.Is<PushMessage>(m => m.Data.Count == 0), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommunicationAttempt(AttemptOutcome.Accepted, "accepted"));
        await using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var clock = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(clock, new Random(1)), clock);
        var claim = new DeliveryClaim
        {
            ValidEvent = true,
            SenderKey = "sender",
            Address = "device",
            Subject = "Subject",
            BodyText = "Body",
            Metadata = metadata
        };

        var result = await dispatch.SendAsync(claim, NotificationDeliveryChannel.Push, new(),
            _ => Task.FromResult(true), default);

        result.Status.Should().Be(DeliveryStatus.Accepted);
    }

    [Theory]
    [InlineData("claim")]
    [InlineData("prepare")]
    [InlineData("marker")]
    public async Task Shutdown_only_reschedules_a_claim_before_its_transmission_marker(string phase)
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Communications",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);

        var clock = TimeProvider.System;
        var channel = NotificationDeliveryChannel.Sms;
        var provider = new CommunicationProvider(channel, "example", "sender");
        var providers = new CommunicationProviders([provider]);
        var options = new DeliveryOptions { BatchSize = 1, PollIntervalSeconds = 1 };
        using var settings = new CommunicationWorkerSettings(new() { [channel] = options }, providers, clock);
        var claim = Claim(0);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new Mock<IDeliveryRepository>(MockBehavior.Strict);
        var sender = new Mock<ISmsSender>();
        var session = sender.As<ICommunicationSession>();
        var calls = 0;
        repository.Setup(x => x.ClaimAsync(provider, "communications.sms", 1, It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (CommunicationProvider _, string _, int _, DateTime _, CancellationToken token) =>
            {
                if (phase == "claim")
                {
                    if (++calls == 1)
                        throw new IOException("Transient claim failure");

                    await AwaitStopAsync(token);
                }

                return (IReadOnlyList<DeliveryClaim>)[claim];
            });
        session.Setup(x => x.PrepareAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) =>
            {
                if (phase == "prepare")
                    await AwaitStopAsync(token);

                return null;
            });
        repository.Setup(x => x.BeginTransmissionAsync(claim, "communications.sms", It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (DeliveryClaim _, string _, DateTime _, CancellationToken token) =>
            {
                await AwaitStopAsync(token);
                return true;
            });
        repository.Setup(x => x.FinishAsync(claim, "communications.sms", It.IsAny<DeliveryResult>(),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await using var services = new ServiceCollection()
            .AddSingleton(repository.Object)
            .AddSingleton(Mock.Of<IUnitOfWork>())
            .AddSingleton(sender.Object)
            .AddSingleton(clock)
            .AddSingleton(new DeliveryPolicy(clock, new Random(1)))
            .AddScoped<CommunicationDispatch>()
            .BuildServiceProvider();
        using var worker = new CommunicationWorker(services.GetRequiredService<IServiceScopeFactory>(),
            providers, settings, [new(NotificationDeliveryChannel.Email, "disabled")], clock,
            NullLogger<CommunicationWorker>.Instance);

        await worker.StartAsync(default);
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await worker.StopAsync(default);
        }

        sender.Verify(x => x.SendAsync(It.IsAny<SmsMessage>(), It.IsAny<CancellationToken>()), Times.Never);
        if (phase == "prepare")
        {
            repository.Verify(x => x.FinishAsync(claim, "communications.sms",
                It.Is<DeliveryResult>(r => r.Status == DeliveryStatus.RetryScheduled && r.ReasonCode == DeliveryReasonCodes.Stopping),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        }
        else
        {
            repository.Verify(x => x.FinishAsync(It.IsAny<DeliveryClaim>(), It.IsAny<string>(), It.IsAny<DeliveryResult>(),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        async Task AwaitStopAsync(CancellationToken token)
        {
            reached.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
    }
}
