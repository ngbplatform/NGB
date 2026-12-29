using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.Persistence.UnitOfWork;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

[Collection(PmIntegrationCollection.Name)]
public sealed partial class CommunicationQueueTests(
    PmIntegrationFixture fixture,
    Xunit.Abstractions.ITestOutputHelper output)
    : IAsyncLifetime
{
    private const string Consumer = "communications.email";
    private static readonly CommunicationProvider Provider = new(NotificationDeliveryChannel.Email, "smtp", "test@example.org", AllowsAttachments: true);

    public Task InitializeAsync() => fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(CommunicationOrigin.WorkCenter, CommunicationSource.WorkCenter)]
    [InlineData(CommunicationOrigin.PlatformJob, CommunicationSource.PlatformJob)]
    [InlineData(CommunicationOrigin.Task, CommunicationSource.Task)]
    public async Task Application_queue_preserves_event_identity_and_renders_safe_snapshots(
        CommunicationOrigin origin,
        CommunicationSource source)
    {
        await using var factory = new PmApiFactory(fixture, new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Smtp:Host"] = "smtp.invalid",
            ["Communications:Smtp:Anonymous"] = "true",
            ["Communications:Email:FromAddress"] = "test@example.org"
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var queue = services.GetRequiredService<ICommunicationQueue>();
        var job = origin == CommunicationOrigin.PlatformJob;
        var channel = NotificationDeliveryChannel.Email;
        var key = job
            ? CommunicationQueue.Digest(new { JobId = "test", RunId = "event", Channel = "email" })
            : CommunicationQueue.Digest(new { Code = "test", DeduplicationKey = "event", channel });
        var legacy = Request(1) with
        {
            Source = source,
            ActorKey = job ? "platform.jobs" : "work-center",
            RequestKey = key,
            Fingerprint = key
        };
        var receipt = await Queue(services).EnqueueAsync(legacy, default);
        var target = legacy.Targets.Single();
        var recipient = new CommunicationRecipient(target.Key, target.Address, job ? null : target.Id);
        var request = new EnqueueCommunicationRequest(origin, "test", "event", channel, [recipient], "Subject", "Hello");

        var replay = await queue.EnqueueAsync(request, default);
        replay.OperationId.Should().Be(receipt.Id);
        replay.DeliveryIds.Should().Equal(receipt.DeliveryIds);

        var next = request with { EventKey = "next", Text = "Hello <name>\nWorld" };
        var fresh = await queue.EnqueueAsync(next, default);
        fresh.OperationId.Should().NotBe(receipt.Id);
        (await queue.EnqueueAsync(next, default)).Should().BeEquivalentTo(fresh);
        var health = await services.GetRequiredService<IOutboxEventRepository>().GetHealthAsync(Consumer, default);
        health.PendingCount.Should().Be(2);

        var history = services.GetRequiredService<ICommunicationHistoryRepository>();
        var query = new DeliveryHistoryQuery(new HistoryScope("system", null, true, true, true, [], []), fresh.DeliveryIds.Single());
        var row = (await history.ReadAsync(query, default)).Should().ContainSingle().Which;
        row.Source.Should().Be((short)source);
        row.RecipientId.Should().Be(recipient.UserId);
        row.Body.Should().Be(next.Text);
        row.Html.Should().Be("<p>Hello &lt;name&gt;<br>World</p>");
    }

    [Fact]
    public async Task Concurrent_duplicate_fanout_reserves_once_and_rejects_changed_content()
    {
        await using var factory = new PmApiFactory(fixture);
        var request = Request(2000);
        var receipts = await Task.WhenAll(EnqueueAsync(), EnqueueAsync());

        receipts[0].DeliveryIds.Should().HaveCount(2000).And.OnlyHaveUniqueItems();
        receipts[1].Should().BeEquivalentTo(receipts[0]);

        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var health = await services.GetRequiredService<IOutboxEventRepository>().GetHealthAsync(Consumer, default);
        health.PendingCount.Should().Be(2000);
        var reader = services.GetRequiredService<ICommunicationHealthReader>();
        var ready = (await reader.ReadAsync([Provider], DateTime.UtcNow, default)).Single();
        ready.Ready.Should().Be(2000);
        ready.Blocked.Should().Be(0);
        var paused = (await reader.ReadAsync([], DateTime.UtcNow, default)).Single();
        paused.Ready.Should().Be(0);
        paused.Blocked.Should().Be(2000);
        var conflicting = () => Queue(services).EnqueueAsync(request with { Targets = request.Targets.Take(1).ToArray() }, default);
        await conflicting.Should().ThrowAsync<CommunicationConflictException>();

        async Task<CommunicationReceipt> EnqueueAsync()
        {
            await using var requestScope = factory.Services.CreateAsyncScope();
            return await Queue(requestScope.ServiceProvider).EnqueueAsync(request, default);
        }
    }

    [Fact]
    public async Task Stale_owner_cannot_send_or_finish_and_uncertain_handoff_survives_reclaim()
    {
        await using var factory = new PmApiFactory(fixture);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var repository = services.GetRequiredService<IDeliveryRepository>();
        var receipt = await Queue(services).EnqueueAsync(Request(1), default);
        var now = DateTime.UtcNow;
        var other = Provider with { SenderKey = "other@example.org" };

        (await ClaimAsync(other)).Should().BeEmpty();
        var first = (await ClaimAsync(Provider)).Should().ContainSingle().Which;
        first.ValidEvent.Should().BeTrue();
        first.Id.Should().Be(receipt.DeliveryIds.Single());
        (await ClaimAsync(Provider)).Should().BeEmpty();

        now = now.AddMinutes(31);
        (await BeginAsync(first)).Should().BeFalse();
        var second = (await ClaimAsync(Provider)).Single();
        second.TransmissionStarted.Should().BeFalse();
        (await BeginAsync(first)).Should().BeFalse();
        (await BeginAsync(second)).Should().BeTrue();
        (await BeginAsync(second)).Should().BeFalse();

        now = now.AddMinutes(31);
        var recovered = (await ClaimAsync(other)).Single();
        recovered.TransmissionStarted.Should().BeTrue();
        (await BeginAsync(recovered)).Should().BeFalse();
        (await EndAsync(second)).Should().BeFalse();
        (await EndAsync(recovered)).Should().BeTrue();
        (await EndAsync(recovered)).Should().BeFalse();
        (await ClaimAsync(Provider)).Should().BeEmpty();

        Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(CommunicationProvider provider)
            => uow.ExecuteInUowTransactionAsync(ct => repository.ClaimAsync(provider, Consumer, 20, now, ct));

        Task<bool> BeginAsync(DeliveryClaim claim)
            => uow.ExecuteInUowTransactionAsync(ct => repository.BeginTransmissionAsync(claim, Consumer, now, ct));

        Task<bool> EndAsync(DeliveryClaim claim)
            => uow.ExecuteInUowTransactionAsync(ct => repository.FinishAsync(claim, Consumer,
                new DeliveryResult(DeliveryStatus.Unknown, "handoff_unknown", null, true, false), now, ct));
    }

    [Fact]
    public async Task Recovery_and_new_deliveries_share_one_limit_across_sender_changes()
    {
        await using var factory = new PmApiFactory(fixture);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var repository = services.GetRequiredService<IDeliveryRepository>();
        var now = DateTime.UtcNow.AddSeconds(1);
        await Queue(services).EnqueueAsync(Request(3), default);
        var old = await ClaimAsync(Provider, 3);
        old.Should().HaveCount(3);
        foreach (var claim in old.Take(2))
        {
            var marked = await uow.ExecuteInUowTransactionAsync(ct =>
                repository.BeginTransmissionAsync(claim, Consumer, now, ct));
            marked.Should().BeTrue();
        }

        var other = Provider with { SenderKey = "replacement@example.test" };
        var queue = ActivatorUtilities.CreateInstance<CommunicationQueue>(services,
            new CommunicationProviders([other]), TimeProvider.System);
        var fresh = await queue.EnqueueAsync(Request(5), default);
        now = now.AddMinutes(31);
        var recovered = await ClaimAsync(other, 3);
        recovered.Should().HaveCount(3);
        recovered.Where(row => row.TransmissionStarted).Select(row => row.EventId)
            .Should().BeEquivalentTo(old.Take(2).Select(row => row.EventId));
        var current = recovered.Single(row => !row.TransmissionStarted);
        fresh.DeliveryIds.Should().Contain(current.Id!.Value);
        (await ClaimAsync(other, 5)).Should().HaveCount(4);
        (await ClaimAsync(Provider, 3)).Should().ContainSingle().Which.EventId.Should().Be(old.Last().EventId);

        Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(CommunicationProvider provider, int count)
            => uow.ExecuteInUowTransactionAsync(ct => repository.ClaimAsync(provider, Consumer, count, now, ct));
    }

    [Fact]
    public async Task History_matches_the_entire_sender_key_of_a_custom_provider()
    {
        await using var factory = new PmApiFactory(fixture);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var provider = new CommunicationProvider(NotificationDeliveryChannel.Sms, "example", new string('s', 512));
        var queue = ActivatorUtilities.CreateInstance<CommunicationQueue>(services,
            new CommunicationProviders([provider]), TimeProvider.System);
        var request = Request(1);
        var target = request.Targets.Single() with { Address = "+12025550123" };
        var receipt = await queue.EnqueueAsync(request with { Channel = provider.Channel, Targets = [target] }, default);

        var history = services.GetRequiredService<ICommunicationHistoryRepository>();
        var query = new DeliveryHistoryQuery(new HistoryScope("system", null, true, false, false, [], []),
            Channel: provider.Channel, Sender: provider.SenderKey);

        var record = (await history.ReadAsync(query, default)).Should().ContainSingle().Which;
        record.Id.Should().Be(receipt.DeliveryIds.Single());
        record.Sender.Should().Be(provider.SenderKey);
        (await history.ReadAsync(query with { Sender = provider.SenderKey[..256] }, default)).Should().BeEmpty();
    }

    [Fact]
    public async Task Failure_after_append_rolls_back_operation_and_queue()
    {
        await using var factory = new PmApiFactory(fixture);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var command = Request(1);
        var fail = () => Queue(services).EnqueueAsync(command, default, (_, _, _) => throw new ApplicationException());

        await fail.Should().ThrowAsync<ApplicationException>();
        var health = await services.GetRequiredService<IOutboxEventRepository>().GetHealthAsync(Consumer, default);
        health.PendingCount.Should().Be(0);
        (await Queue(services).EnqueueAsync(command, default)).DeliveryIds.Should().ContainSingle();
    }

    private static CommunicationQueue Queue(IServiceProvider services)
        => ActivatorUtilities.CreateInstance<CommunicationQueue>(services, new CommunicationProviders([Provider]), TimeProvider.System);

    private static CommunicationCommand Request(int count)
    {
        var content = new CommunicationContent("test", "test", "1", "Subject", "Hello", "<p>Hello</p>");
        var recipients = Enumerable.Range(1, count).Select(i =>
            new CommunicationTarget(RecipientKind.User, Guid.NewGuid(), i.ToString(), $"test{i}@example.org", null, content)).ToArray();

        return new CommunicationCommand(CommunicationSource.WorkCenter, "test", "system", Guid.NewGuid().ToString(),
            Provider.Channel, recipients);
    }
}
