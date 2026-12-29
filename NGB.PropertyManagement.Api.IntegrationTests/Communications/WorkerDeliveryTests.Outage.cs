using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Testing.Communications;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class WorkerDeliveryTests
{
    [Fact]
    public async Task Smtp_outage_allows_only_one_probe_per_window_and_does_not_starve_sms()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct = timeout.Token;
        var clock = new AdjustableTime();
        var sms = new SmsSender();
        await using var smtp = new CommunicationSmtpFixture { Offline = true };
        using var worker = Worker(new Sender(), settings =>
        {
            settings["Communications:Email:Parallelism"] = "1";
            settings["Communications:Sms:PollIntervalSeconds"] = "1";
        }, services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.RemoveAll<IEmailSender>();
            services.AddScoped<IEmailSender>(_ => smtp.CreateSender());
            services.AddSingleton(new CommunicationProvider(NotificationDeliveryChannel.Sms, "sms", "test"));
            services.AddSingleton<ISmsSender>(sms);
        });
        await using var scope = worker.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var queue = services.GetRequiredService<CommunicationQueue>();
        var history = services.GetRequiredService<ICommunicationHistoryRepository>();
        var health = services.GetRequiredService<HealthCheckService>();
        var query = new HistoryQuery(new HistoryScope("system", null, true, false, false, [], []),
            new(), (short)NotificationDeliveryChannel.Email, null, null, null, null);
        var command = Notice("outage", 45);
        var queued = await queue.EnqueueAsync(command, ct);
        await worker.StartAsync(ct);
        try
        {
            await WaitForRetriesAsync(3);
            (await health.CheckHealthAsync(ct)).Status.Should().Be(HealthStatus.Degraded);

            var text = Notice("sms", 1);
            await queue.EnqueueAsync(text with
            {
                Channel = NotificationDeliveryChannel.Sms,
                Targets = [text.Targets.Single() with { Address = "+12025550100" }]
            }, ct);
            while (sms.Messages.IsEmpty)
                await Task.Delay(25, ct);

            smtp.Connections.Should().Be(3);
            for (var probe = 1; probe <= 2; probe++)
            {
                clock.Advance(TimeSpan.FromSeconds(61));
                await WaitForRetriesAsync(3 + probe);
                smtp.Connections.Should().Be(3 + probe);
                smtp.Messages.Should().BeEmpty();
            }

            smtp.Offline = false;
            clock.Advance(TimeSpan.FromSeconds(61));
            while ((await history.SearchAsync(query, ct)).Any(x => x.Status != (short)DeliveryStatus.Accepted))
                await Task.Delay(50, ct);

            var final = await history.SearchAsync(query, ct);
            final.Select(x => x.Id).Should().BeEquivalentTo(queued.DeliveryIds);
            final.Sum(x => x.Attempts).Should().Be(queued.DeliveryIds.Length + 5);
            smtp.Messages.Select(x => x.Envelope).Should().BeEquivalentTo(command.Targets.Select(x => x.Address));
            smtp.Messages.Select(x => x.Message.MessageId).Should().OnlyHaveUniqueItems();
            sms.Messages.Should().ContainSingle().Which.Number.Should().Be("+12025550100");
            // The monitor refreshes every 30 seconds of wall time, independently of the simulated cooldown.
            while ((await health.CheckHealthAsync(ct)).Status != HealthStatus.Healthy)
                await Task.Delay(200, ct);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        }

        async Task WaitForRetriesAsync(int total)
        {
            while (true)
            {
                var rows = await history.SearchAsync(query, ct);
                if (rows.Sum(x => x.Attempts) >= total)
                {
                    rows.Should().HaveCount(45).And.OnlyContain(x => x.Status == (short)DeliveryStatus.Queued
                        || x.Status == (short)DeliveryStatus.RetryScheduled);
                    rows.Sum(x => x.Attempts).Should().Be(total);
                    return;
                }

                await Task.Delay(25, ct);
            }
        }
    }

    private sealed class SmsSender : ISmsSender
    {
        public ConcurrentQueue<SmsMessage> Messages { get; } = new();

        public Task<CommunicationAttempt> SendAsync(SmsMessage message, CancellationToken ct)
        {
            Messages.Enqueue(message);
            return Task.FromResult(new CommunicationAttempt(AttemptOutcome.Accepted, "accepted"));
        }
    }

    private sealed class AdjustableTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(GetTimestamp());

        public void Advance(TimeSpan amount) => Interlocked.Add(ref _ticks, amount.Ticks);
    }
}
