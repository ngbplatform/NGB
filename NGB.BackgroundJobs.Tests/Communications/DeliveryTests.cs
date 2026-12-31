using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Communications.Smtp.DependencyInjection;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed partial class DeliveryTests
{
    private static readonly DeliveryResult Success = new(DeliveryStatus.Accepted, "accepted", null, true, false)
    {
        ProviderOutcome = AttemptOutcome.Accepted
    };

    private static readonly DeliveryResult Unavailable = new(DeliveryStatus.RetryScheduled, "provider_unavailable", null, true, false)
    {
        ProviderOutcome = AttemptOutcome.ProviderUnavailable
    };

    [Theory]
    [InlineData(NotificationDeliveryChannel.InApp)]
    [InlineData((NotificationDeliveryChannel)int.MaxValue)]
    public void Sender_resolution_requires_an_external_channel(NotificationDeliveryChannel channel)
    {
        var resolve = () => CommunicationDispatch.SenderType(channel);

        var error = resolve.Should().Throw<NgbArgumentOutOfRangeException>().Which;
        error.ParamName.Should().Be("channel");
        error.ActualValue.Should().Be(channel);
    }

    [Fact]
    public void Every_external_channel_resolves_its_declared_sender_contract()
    {
        foreach (var channel in Enum.GetValues<NotificationDeliveryChannel>())
        {
            if (ExternalChannelAttribute.For(channel) is { } profile)
                CommunicationDispatch.SenderType(channel).Should().Be(profile.SenderType);
        }
    }

    [Fact]
    public async Task Failed_preparation_prevents_marking_or_sending_the_message()
    {
        var sender = new Mock<ISmsSender>();
        sender.As<ICommunicationSession>().Setup(x => x.PrepareAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CommunicationAttempt(AttemptOutcome.AuthenticationRequired, "credentials"));
        await using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var clock = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(clock, new Random(1)), clock);
        var beginTransmission = new Mock<Func<CancellationToken, Task<bool>>>();

        var result = await dispatch.SendAsync(Claim(0), NotificationDeliveryChannel.Sms, new(),
            beginTransmission.Object, default);

        result.Status.Should().Be(DeliveryStatus.RetryScheduled);
        result.ReasonCode.Should().Be(DeliveryReasonCodes.AuthenticationRequired);
        result.CountAttempt.Should().BeFalse();
        beginTransmission.Verify(x => x(It.IsAny<CancellationToken>()), Times.Never);
        sender.Verify(x => x.SendAsync(It.IsAny<SmsMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_prepared_sender_cannot_send_after_losing_ownership()
    {
        var sender = new Mock<ISmsSender>();
        var session = sender.As<ICommunicationSession>();
        session.Setup(x => x.PrepareAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((CommunicationAttempt?)null);
        await using var services = new ServiceCollection().AddSingleton(sender.Object).BuildServiceProvider();
        var clock = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(clock, new Random(1)), clock);

        var result = await dispatch.SendAsync(Claim(0), NotificationDeliveryChannel.Sms, new(), token =>
        {
            session.Verify(x => x.PrepareAsync(token), Times.Once);
            return Task.FromResult(false);
        }, default);

        result.Status.Should().Be(DeliveryStatus.RetryScheduled);
        result.ReasonCode.Should().Be(DeliveryReasonCodes.OwnershipLost);
        result.CountAttempt.Should().BeFalse();
        sender.Verify(x => x.SendAsync(It.IsAny<SmsMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Sliding_window_spans_batches_and_does_not_queue_permits()
    {
        var time = new Clock();
        var gate = new ProviderGate(new DeliveryOptions { RateLimitPerMinute = 2 }, time);
        gate.Capacity(4).Should().Be(2);
        gate.Start();
        gate.Complete(Success);
        time.Advance(2);
        gate.Capacity(4).Should().Be(1);
        gate.Start();
        gate.Complete(Success);
        time.Advance(57);
        gate.Capacity(4).Should().Be(0);
        time.Advance(1);
        gate.Capacity(4).Should().Be(1);
        time.Advance(2);
        gate.Capacity(4).Should().Be(2);
    }

    [Fact]
    public void Open_circuit_ignores_late_success_and_allows_one_recovery_probe()
    {
        var time = new Clock();
        var gate = new ProviderGate(new DeliveryOptions(), time);
        gate.Capacity(4).Should().Be(4);
        for (var i = 0; i < 4; i++)
            gate.Start();

        for (var i = 0; i < 3; i++)
            gate.Complete(Unavailable);

        gate.Complete(Success);
        gate.State.Should().Be(ProviderGateState.Open);
        gate.Capacity(4).Should().Be(0);
        time.Advance(60);
        gate.Capacity(4).Should().Be(1);
        gate.Start();
        gate.State.Should().Be(ProviderGateState.HalfOpen);
        gate.Capacity(4).Should().Be(0);
        gate.Complete(Unavailable);
        gate.Capacity(4).Should().Be(0);
        time.Advance(60);
        gate.Start();
        gate.Complete(Success);
        gate.State.Should().Be(ProviderGateState.Closed);
        gate.Capacity(4).Should().Be(4);
    }

    [Theory]
    [InlineData("sms_unconfirmed")]
    [InlineData("handoff_unknown")]
    [InlineData("accepted")]
    public void Uncertain_provider_response_cannot_close_a_half_open_circuit(string diagnostic)
    {
        var clock = new Clock();
        var gate = new ProviderGate(new DeliveryOptions(), clock);
        var policy = new DeliveryPolicy(clock, new Random(1));
        var uncertain = policy.Resolve(Claim(0), new(AttemptOutcome.Unknown, diagnostic), new());
        for (var i = 0; i < 3; i++)
        {
            gate.Start();
            gate.Complete(uncertain);
        }

        gate.State.Should().Be(ProviderGateState.Open);
        clock.Advance(60);
        gate.Capacity(3).Should().Be(1);
        gate.Start();
        gate.Complete(uncertain);
        gate.State.Should().Be(ProviderGateState.Open);
        gate.Capacity(3).Should().Be(0);

        clock.Advance(60);
        gate.Start();
        gate.Complete(Success with { ReasonCode = "provider_unavailable" });
        gate.State.Should().Be(ProviderGateState.Closed);
    }

    [Fact]
    public void Authentication_pauses_without_consuming_the_last_attempt()
    {
        var time = new Clock();
        var policy = new DeliveryPolicy(time, new Random(1));
        var gate = new ProviderGate(new DeliveryOptions(), time);
        var result = policy.Resolve(Claim(4), new(AttemptOutcome.AuthenticationRequired, "secret"), new());
        result.Status.Should().Be(DeliveryStatus.RetryScheduled);
        result.CountAttempt.Should().BeFalse();
        result.ReasonCode.Should().Be("authentication_required");
        gate.Start();
        gate.Complete(result);
        time.Advance(86400);
        gate.State.Should().Be(ProviderGateState.AuthenticationRequired);
        gate.Capacity(1).Should().Be(0);
    }

    [Theory]
    [InlineData(AttemptOutcome.Accepted, 0, DeliveryStatus.Accepted)]
    [InlineData(AttemptOutcome.Unknown, 0, DeliveryStatus.Unknown)]
    [InlineData(AttemptOutcome.PermanentFailure, 0, DeliveryStatus.Failed)]
    [InlineData(AttemptOutcome.TemporaryFailure, 3, DeliveryStatus.RetryScheduled)]
    [InlineData(AttemptOutcome.TemporaryFailure, 4, DeliveryStatus.Failed)]
    [InlineData(AttemptOutcome.ProviderUnavailable, 4, DeliveryStatus.Failed)]
    public void Attempt_budget_jitter_and_safe_diagnostics(AttemptOutcome outcome, int attempts, DeliveryStatus status)
    {
        var time = new Clock();
        var policy = new DeliveryPolicy(time, new Random(3));
        var result = policy.Resolve(Claim(attempts), new(outcome, "sensitive", "address@example.test"), new());
        result.Status.Should().Be(status);
        result.ReasonCode.Should().NotContain("sensitive");
        result.ProviderId.Should().BeNull();
        if (status == DeliveryStatus.RetryScheduled)
            result.RetryAtUtc.Should().BeOnOrAfter(time.GetUtcNow().UtcDateTime.AddSeconds(96))
                .And.BeOnOrBefore(time.GetUtcNow().UtcDateTime.AddSeconds(144));
        else
            result.RetryAtUtc.Should().BeNull();
    }

    [Theory]
    [InlineData(0, 0, 12, 18)]
    [InlineData(1, 0, 24, 36)]
    [InlineData(0, 45, 45, 45)]
    [InlineData(8, 0, 2880, 3600)]
    [InlineData(18, 7200, 3600, 3600)]
    public void Retry_delay_respects_jitter_provider_hint_and_ceiling(int attempts, int hint, int min, int max)
    {
        var clock = new Clock();
        var policy = new DeliveryPolicy(clock, new Random(7));
        var attempt = new CommunicationAttempt(AttemptOutcome.TemporaryFailure, "retry",
            RetryAfter: TimeSpan.FromSeconds(hint));

        var result = policy.Resolve(Claim(attempts), attempt, new DeliveryOptions { MaxAttempts = 20 });

        result.RetryAtUtc.Should().BeOnOrAfter(clock.GetUtcNow().UtcDateTime.AddSeconds(min))
            .And.BeOnOrBefore(clock.GetUtcNow().UtcDateTime.AddSeconds(max));
    }

    [Theory]
    [InlineData("sms_queued", "sms_queued")]
    [InlineData("sms-v1.queued", "sms-v1.queued")]
    [InlineData("unlisted", "accepted")]
    [InlineData("a@example.org", "accepted")]
    [InlineData("throw", "accepted")]
    public async Task Diagnostics_are_optional_and_cannot_change_an_accepted_handoff(string code, string expected)
    {
        await using var services = new ServiceCollection().AddSingleton<ISmsSender>(new DiagnosticSender(code)).BuildServiceProvider();
        var time = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(time, new Random(1)), time);
        var result = await dispatch.SendAsync(Claim(0), NotificationDeliveryChannel.Sms, new(), _ => Task.FromResult(true), default);

        result.ReasonCode.Should().Be(expected);
        result.Status.Should().Be(DeliveryStatus.Accepted);
        result.ProviderOutcome.Should().Be(AttemptOutcome.Accepted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Worker_uses_the_ownership_check_even_if_a_provider_returns_the_same_diagnostic(bool ownsClaim)
    {
        var clock = TimeProvider.System;
        var channel = NotificationDeliveryChannel.Sms;
        var provider = new CommunicationProvider(channel, "example", "sender");
        var providers = new CommunicationProviders([provider]);
        var options = new DeliveryOptions { BatchSize = 1 };
        using var settings = new CommunicationWorkerSettings(new() { [channel] = options }, providers, clock);
        var claim = Claim(0);
        var nextBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new Mock<IDeliveryRepository>(MockBehavior.Strict);
        repository.SetupSequence(x => x.ClaimAsync(provider, "communications.sms", 1, It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([claim])
            .ReturnsAsync(() =>
            {
                nextBatch.TrySetResult();
                return Array.Empty<DeliveryClaim>();
            });
        repository.Setup(x => x.BeginTransmissionAsync(claim, "communications.sms", It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(ownsClaim);
        repository.Setup(x => x.FinishAsync(claim, "communications.sms", It.IsAny<DeliveryResult>(),
                It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await using var services = new ServiceCollection()
            .AddSingleton(repository.Object)
            .AddSingleton(Mock.Of<IUnitOfWork>())
            .AddSingleton<ISmsSender>(new DiagnosticSender("ownership_lost"))
            .AddSingleton(clock)
            .AddSingleton(new DeliveryPolicy(clock, new Random(1)))
            .AddScoped<CommunicationDispatch>()
            .BuildServiceProvider();
        using var worker = new CommunicationWorker(services.GetRequiredService<IServiceScopeFactory>(),
            providers, settings, [], clock, NullLogger<CommunicationWorker>.Instance);

        await worker.StartAsync(default);
        try
        {
            await nextBatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(default);
        }

        repository.Verify(x => x.BeginTransmissionAsync(claim, "communications.sms", It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(x => x.FinishAsync(claim, "communications.sms", It.IsAny<DeliveryResult>(),
            It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), ownsClaim ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task Lost_ownership_and_uncertain_recovery_never_invoke_a_sender()
    {
        await using var services = new ServiceCollection().AddSingleton<ISmsSender, UnexpectedSender>().BuildServiceProvider();
        var time = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(time, new Random(1)), time);
        var lost = await dispatch.SendAsync(Claim(0), NotificationDeliveryChannel.Sms, new(), _ => Task.FromResult(false), default);
        lost.ReasonCode.Should().Be("ownership_lost");
        var recovered = await dispatch.SendAsync(Claim(0, true), NotificationDeliveryChannel.Sms, new(),
            _ => throw new InvalidOperationException(), default);
        recovered.Status.Should().Be(DeliveryStatus.Unknown);
        recovered.ReasonCode.Should().Be("handoff_unknown");
        recovered.ProviderOutcome.Should().BeNull();
        recovered.RetryAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task Disabled_module_ignores_invalid_configuration_and_registers_no_worker()
    {
        var config = new ConfigurationManager { ["Communications:Smtp:Port"] = "-1" };
        var services = new ServiceCollection().AddNgbSmtp(config, true).AddNgbCommunicationWorker(config);
        await using var provider = services.BuildServiceProvider();
        provider.GetServices<IHostedService>().Should().BeEmpty();
        provider.GetServices<IEmailSender>().Should().BeEmpty();
        provider.GetService<CommunicationMaintenanceOptions>()!.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task Empty_provider_is_optional_and_health_reports_blocked_work()
    {
        var config = new ConfigurationManager { ["FeatureManagement:Communications"] = "true" };
        var services = new ServiceCollection().AddLogging().AddNgbSmtp(config, true).AddNgbCommunicationWorker(config);
        var reader = new Reader();
        services.AddSingleton<ICommunicationHealthReader>(reader);
        await using var provider = services.BuildServiceProvider();
        provider.GetServices<IEmailSender>().Should().BeEmpty();
        provider.GetServices<CommunicationConfigurationIssue>().Should().ContainSingle();

        var monitor = provider.GetRequiredService<CommunicationHealth>();
        await monitor.StartAsync(default);
        try
        {
            await reader.Sampled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (monitor.Evaluate().Status == HealthStatus.Healthy)
                await Task.Delay(10, deadline.Token);
            monitor.Evaluate().Status.Should().Be(HealthStatus.Degraded);
        }
        finally
        {
            await monitor.StopAsync(default);
        }
    }

    [Fact]
    public async Task Duplicate_registration_is_idempotent_but_two_senders_are_rejected()
    {
        var config = new ConfigurationManager
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Email:FromAddress"] = "owner@example.test",
            ["Communications:Smtp:Host"] = "localhost",
            ["Communications:Smtp:Anonymous"] = "true"
        };

        var services = new ServiceCollection().AddLogging().AddNgbSmtp(config, true).AddNgbSmtp(config, true)
            .AddNgbCommunicationWorker(config).AddNgbCommunicationWorker(config);
        await using var provider = services.BuildServiceProvider();
        provider.GetServices<CommunicationProvider>().Should().ContainSingle();
        provider.GetServices<IHostedService>().OfType<CommunicationWorker>().Should().ContainSingle();

        var invalid = new ServiceCollection().AddNgbSmtp(config, true);
        invalid.AddScoped<IEmailSender>(_ => throw new InvalidOperationException());
        var action = () => invalid.AddNgbCommunicationWorker(config);
        action.Should().Throw<NgbConfigurationViolationException>();

        config["Communications:Smtp:Username"] = "synthetic";
        var anonymous = () => new ServiceCollection().AddNgbSmtp(config, true);
        anonymous.Should().Throw<NgbConfigurationViolationException>();
    }

    [Fact]
    public async Task Typed_senders_receive_independent_payloads_and_do_not_replay_an_uncertain_device()
    {
        var sender = new RecordingSender();
        await using var services = new ServiceCollection()
            .AddSingleton<ISmsSender>(sender)
            .AddSingleton<IPushNotificationSender>(sender)
            .AddSingleton<IMessengerSender>(sender)
            .BuildServiceProvider();
        var time = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(time, new Random(1)), time);
        var handoffs = 0;
        var first = await SendAsync(NotificationDeliveryChannel.Push, "opaque-1");
        first.Status.Should().Be(DeliveryStatus.Unknown);
        first.ReasonCode.Should().Be("handoff_unknown");
        first.RetryAtUtc.Should().BeNull();

        (await SendAsync(NotificationDeliveryChannel.Push, "opaque-2")).Status.Should().Be(DeliveryStatus.Accepted);
        (await SendAsync(NotificationDeliveryChannel.Messenger, "destination")).Status.Should().Be(DeliveryStatus.Accepted);
        (await SendAsync(NotificationDeliveryChannel.Sms, "+12025550123")).Status.Should().Be(DeliveryStatus.Accepted);
        handoffs.Should().Be(4);
        sender.Push.Select(x => x.Device).Should().Equal("opaque-1", "opaque-2");
        sender.Push.Should().OnlyContain(x => x.Title == "Title" && x.Text == "Text" && x.Data["type"] == "test");
        sender.Messenger.Should().ContainSingle().Which.Should().Be(new MessengerMessage("destination", "Text"));
        sender.Sms.Should().ContainSingle().Which.Should().Be(new SmsMessage("+12025550123", "Text"));

        Task<DeliveryResult> SendAsync(NotificationDeliveryChannel channel, string address)
        {
            var claim = new DeliveryClaim
            {
                ValidEvent = true,
                SenderKey = "sender",
                Address = address,
                Subject = "Title",
                BodyText = "Text",
                Metadata = """{"type":"test"}"""
            };

            return dispatch.SendAsync(claim, channel, new(), _ =>
            {
                handoffs++;
                return Task.FromResult(true);
            }, default);
        }
    }

    [Theory]
    [InlineData(NotificationDeliveryChannel.Sms)]
    [InlineData(NotificationDeliveryChannel.Push)]
    [InlineData(NotificationDeliveryChannel.Messenger)]
    public async Task Unsupported_files_fail_before_resolving_storage_or_marking_a_handoff(NotificationDeliveryChannel channel)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var time = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(time, new Random(1)), time);
        var claim = Claim(0);
        claim.Files = [new DeliveryFile("key", true, "test.xlsx", "application/octet-stream", 1, null)];

        var result = await dispatch.SendAsync(claim, channel, new(), _ => throw new InvalidOperationException(), default);

        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ReasonCode.Should().Be("attachments_unsupported");
        result.ProviderOutcome.Should().BeNull();
        result.CountAttempt.Should().BeFalse();
    }

    [Theory]
    [InlineData(11, 1)]
    [InlineData(1, 15728641)]
    public async Task Dispatch_enforces_the_current_file_limits_before_opening_storage(int count, long size)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var time = new Clock();
        var dispatch = new CommunicationDispatch(services, new DeliveryPolicy(time, new Random(1)), time);
        var claim = Claim(0);
        claim.Files = Enumerable.Range(0, count).Select(index =>
            new DeliveryFile($"snapshots/{index}", true, "test.xlsx", "application/octet-stream", size, null)).ToArray();
        var result = await dispatch.SendAsync(claim, NotificationDeliveryChannel.Email, new(),
            _ => throw new InvalidOperationException(), default);
        result.Status.Should().Be(DeliveryStatus.Failed);
        result.ReasonCode.Should().Be("attachment_limit");
        result.CountAttempt.Should().BeFalse();
    }

    private sealed class RecordingSender : ISmsSender, IPushNotificationSender, IMessengerSender
    {
        private static readonly CommunicationAttempt Accepted = new(AttemptOutcome.Accepted, "accepted");
        public List<SmsMessage> Sms { get; } = [];
        public List<PushMessage> Push { get; } = [];
        public List<MessengerMessage> Messenger { get; } = [];

        public Task<CommunicationAttempt> SendAsync(SmsMessage message, CancellationToken ct)
        {
            Sms.Add(message);
            return Task.FromResult(Accepted);
        }

        public Task<CommunicationAttempt> SendAsync(PushMessage message, CancellationToken ct)
        {
            Push.Add(message);
            if (message.Device == "opaque-1")
                throw new IOException("Provider disconnected.");

            return Task.FromResult(Accepted);
        }

        public Task<CommunicationAttempt> SendAsync(MessengerMessage message, CancellationToken ct)
        {
            Messenger.Add(message);
            return Task.FromResult(Accepted);
        }
    }

    private static DeliveryClaim Claim(int count, bool started = false)
        => new()
        {
            AttemptCount = count,
            TransmissionStarted = started,
            ValidEvent = true,
            SenderKey = "sender",
            Address = "+12025550123",
            Subject = "Subject",
            BodyText = "Text"
        };

    private sealed class DiagnosticSender(string diagnostic) : ISmsSender, ICommunicationDiagnosticCodes
    {
        public Task<CommunicationAttempt> SendAsync(SmsMessage message, CancellationToken ct)
            => Task.FromResult(new CommunicationAttempt(AttemptOutcome.Accepted, diagnostic));

        public bool IsSafeCode(string code)
            => code == "throw" ? throw new InvalidOperationException() : code != "unlisted";
    }

    private sealed class UnexpectedSender : ISmsSender
    {
        public Task<CommunicationAttempt> SendAsync(SmsMessage message, CancellationToken ct)
            => throw new InvalidOperationException();
    }

    private sealed class Reader : ICommunicationHealthReader
    {
        public TaskCompletionSource Sampled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<DeliveryHealth>> ReadAsync(
            IReadOnlyCollection<CommunicationProvider> providers,
            DateTime now,
            CancellationToken ct)
        {
            Sampled.TrySetResult();
            return Task.FromResult<IReadOnlyList<DeliveryHealth>>([new(2, 0, 0, 0, 1, 0, 0, 0, null)]);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long _seconds;

        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => _seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(_seconds);

        public void Advance(int seconds) => _seconds += seconds;
    }
}
