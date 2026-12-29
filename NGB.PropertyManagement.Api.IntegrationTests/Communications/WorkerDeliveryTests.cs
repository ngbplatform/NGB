using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.Contracts;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.DependencyInjection;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

[Collection(PmIntegrationCollection.Name)]
public sealed partial class WorkerDeliveryTests(PmIntegrationFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Two_workers_share_postgres_and_resume_a_paused_channel_without_losing_an_attempt()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var sender = new Sender();
        using var first = Worker(sender);
        var content = new CommunicationContent("notice", "notice", "1", "Notice", "Text", "<p>Text</p>");
        var recipients = Enumerable.Range(1, 40).Select(index =>
            new CommunicationTarget(RecipientKind.User, Guid.CreateVersion7(), index.ToString(),
                $"user{index}@example.test", null, content)).ToArray();

        await using var scope = first.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<CommunicationQueue>();
        await queue.EnqueueAsync(new CommunicationCommand(CommunicationSource.WorkCenter, "notice", "system",
            "batch", NotificationDeliveryChannel.Email, recipients), ct);
        var history = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var query = new HistoryQuery(new HistoryScope("system", null, true, false, false, [], []),
            new(), null, null, null, null, null);

        await first.StartAsync(ct);
        while (!(await history.SearchAsync(query, ct)).Any(x => x.Status == (short)DeliveryStatus.RetryScheduled))
            await Task.Delay(50, ct);

        await first.StopAsync(ct);
        var paused = await history.SearchAsync(query, ct);
        paused.Should().HaveCount(40).And.OnlyContain(row => row.Attempts == 0);
        sender.Messages.Should().BeEmpty();

        sender.Configured = true;
        using var second = Worker(sender);
        using var third = Worker(sender);
        await Task.WhenAll(second.StartAsync(ct), third.StartAsync(ct));
        while ((await history.SearchAsync(query, ct)).Any(row => row.Status < (short)DeliveryStatus.Accepted))
            await Task.Delay(50, ct);

        await Task.WhenAll(second.StopAsync(ct), third.StopAsync(ct));
        var rows = await history.SearchAsync(query, ct);
        rows.Should().HaveCount(40).And.OnlyContain(row => row.Attempts == 1 && row.Status == (short)DeliveryStatus.Accepted);
        sender.Messages.Select(message => message.Address).Should().BeEquivalentTo(recipients.Select(row => row.Address));
        sender.Messages.Select(message => message.MessageId).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 12)]
    public async Task Job_alerts_respect_outcomes_deduplicate_and_require_system_visibility(bool includeOptional, int expected)
    {
        var sender = new Sender();
        using var host = Worker(sender, settings =>
        {
            settings["Communications:JobNotifications:Enabled"] = "true";
            settings["Communications:JobNotifications:Recipients"] = "operator@example.test,other@example.test,OPERATOR@example.test";
            settings["Communications:JobNotifications:IncludeCancelled"] = includeOptional.ToString();
            settings["Communications:JobNotifications:IncludeSkippedOverlap"] = includeOptional.ToString();
        });
        var notifier = host.Services.GetRequiredService<IPlatformJobNotifier>();
        var now = DateTime.UtcNow;
        var job = new PlatformJobRunResult("job", "success", PlatformJobRunOutcome.Succeeded,
            now, now, 1, new Dictionary<string, long>(), null);
        await notifier.NotifyAsync(job, default);
        foreach (var outcome in Enum.GetValues<PlatformJobRunOutcome>().Where(x => x != PlatformJobRunOutcome.Succeeded))
        {
            var run = job with { Outcome = outcome, RunId = outcome.ToString(), Error = new IOException("private-error") };
            await notifier.NotifyAsync(run, default);
            await notifier.NotifyAsync(run, default);
        }

        foreach (var counter in new[] { "problem", "problem_count" })
        {
            var run = job with { RunId = counter, Counters = new Dictionary<string, long> { [counter] = 1 } };
            await notifier.NotifyAsync(run, default);
        }

        await using var scope = host.Services.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var principal = new HistoryScope("system", null, true, false, false, [], []);
        var query = new HistoryQuery(principal, new(), null, null, null, null, null);
        (await history.SearchAsync(query, default)).Should().BeEmpty();
        var system = query with { Scope = principal with { ViewSystem = true, ViewAll = false } };
        var alerts = await history.SearchAsync(system, default);
        alerts.Should().HaveCount(expected).And.OnlyContain(row => row.Source == (short)CommunicationSource.PlatformJob);
        alerts.Select(x => x.Address).Distinct().Should().BeEquivalentTo("operator@example.test", "other@example.test");
        var detail = (await history.SearchAsync(system with { DeliveryId = alerts[0].Id }, default)).Single();
        detail.Body.Should().NotContain("private-error");
        detail.Html.Should().NotContain("private-error");
        sender.Messages.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(365, 1)]
    public async Task Maintenance_bounds_each_run_and_never_expires_pending_deliveries(int retention, int expected)
    {
        var sender = new Sender { Configured = true };
        using var host = Worker(sender, settings =>
        {
            settings["Communications:Maintenance:BatchSize"] = "1";
            settings["Communications:Maintenance:BatchesPerRun"] = "2";
            settings["Communications:RetentionDays"] = retention.ToString();
        });
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var provider = services.GetRequiredService<CommunicationProvider>();
        var queue = services.GetRequiredService<CommunicationQueue>();
        var history = services.GetRequiredService<ICommunicationHistoryRepository>();
        var deliveries = services.GetRequiredService<IDeliveryRepository>();
        var uow = services.GetRequiredService<IUnitOfWork>();
        var query = new HistoryQuery(new HistoryScope("system", null, true, false, false, [], []),
            new(), null, null, null, null, null);
        const string consumer = "communications.email";

        for (var index = 0; index < 4; index++)
        {
            var content = new CommunicationContent("test", "test", "1", "Subject", "Text", "<p>Text</p>");
            var target = new CommunicationTarget(RecipientKind.User, Guid.NewGuid(), "key", "user@example.test", null, content);
            await queue.EnqueueAsync(new CommunicationCommand(CommunicationSource.WorkCenter, "test", "system",
                $"attempt-{index}", NotificationDeliveryChannel.Email, [target]), default);
        }

        var now = DateTime.UtcNow;
        var claims = await uow.ExecuteInUowTransactionAsync(ct => deliveries.ClaimAsync(provider, consumer, 3, now, ct));
        claims.Should().HaveCount(3);
        foreach (var claim in claims)
        {
            var result = new DeliveryResult(DeliveryStatus.Failed, "invalid_snapshot", null, false, true);
            await uow.ExecuteInUowTransactionAsync(ct => deliveries.FinishAsync(claim, consumer, result, now, ct));
        }

        var maintenance = ActivatorUtilities.CreateInstance<CommunicationMaintenance>(services, new FutureTime(now.AddDays(366)));
        await maintenance.RunAsync(default);
        var page = await history.SearchAsync(query, default);
        page.Count(x => x.Status == (short)DeliveryStatus.Failed).Should().Be(expected);
        page.Count(x => x.Status == (short)DeliveryStatus.Queued).Should().Be(1);
        await maintenance.RunAsync(default);
        (await history.SearchAsync(query, default)).Should().HaveCount(retention == 0 ? 4 : 1);
    }

    private sealed class FutureTime(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private IHost Worker(
        Sender sender,
        Action<ConfigurationManager>? configure = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var configuration = new ConfigurationManager
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Email:PollIntervalSeconds"] = "1"
        };
        configure?.Invoke(configuration);
        return new HostBuilder().ConfigureServices(services =>
        {
            services.AddNgbPostgres(fixture.ConnectionString);
            services.AddSingleton(new CommunicationProvider(NotificationDeliveryChannel.Email, "fixture", "owner@example.test"));
            services.AddSingleton<IEmailSender>(sender);
            configureServices?.Invoke(services);
            services.AddNgbCommunicationWorker(configuration);
        }).Build();
    }

    private sealed class Sender : IEmailSender, ICommunicationSession
    {
        public bool Configured { get; set; }
        public ConcurrentQueue<EmailMessage> Messages { get; } = new();

        public Task<CommunicationAttempt?> PrepareAsync(CancellationToken ct)
            => Task.FromResult<CommunicationAttempt?>(Configured
                ? null
                : new CommunicationAttempt(AttemptOutcome.AuthenticationRequired, "authentication_required"));

        public async Task<CommunicationAttempt> SendAsync(EmailMessage message, CancellationToken ct)
        {
            await Task.Delay(10, ct);
            Messages.Enqueue(message);
            return new CommunicationAttempt(AttemptOutcome.Accepted, "accepted");
        }
    }
}
