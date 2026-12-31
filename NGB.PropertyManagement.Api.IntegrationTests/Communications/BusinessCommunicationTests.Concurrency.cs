using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Persistence.AuditLog;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.UnitOfWork;
using Xunit;
using static NGB.PropertyManagement.Api.IntegrationTests.Communications.CommunicationLeaseSeed;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class BusinessCommunicationTests
{
    [Fact]
    public async Task First_concurrent_sends_recheck_the_bootstrap_admin_after_user_creation()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var client = CreateClient(factory, host);
        var subject = new JwtSecurityTokenHandler().ReadJwtToken(client.DefaultRequestHeaders.Authorization!.Parameter).Subject;
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease,
            await SeedLeaseAsync(factory));
        var statement = await PrepareStatementAsync(client, target);
        var draft = await PrepareReminderAsync(client, target, []);
        var preview = await PostAsync<CommunicationPreviewDto>(client, "preview", draft);
        var reminder = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());

        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IPlatformUserRepository>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        (await users.GetByAuthSubjectAsync(subject, ct)).Should().BeNull();

        // Let the reminder create the user between the statement's two permission checks.
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.BeforeRead = () =>
        {
            reading.TrySetResult();
            return resume.Task.WaitAsync(ct);
        };

        var sending = client.PostAsJsonAsync($"{Root}/send", statement.Confirmation, Json, ct);
        try
        {
            await reading.Task.WaitAsync(ct);
            using var accepted = await client.PostAsJsonAsync($"{Root}/send", reminder, Json, ct);
            accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
            var user = await users.GetByAuthSubjectAsync(subject, ct);
            user.Should().NotBeNull();
            user!.IsActive.Should().BeTrue();
        }
        finally
        {
            resume.TrySetResult();
        }

        using var blocked = await sending;
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await outbox.GetHealthAsync("communications.email", ct)).PendingCount.Should().Be(1);

        var queued = await PostAsync<CommunicationQueuedDto>(client, "send", statement.Confirmation);
        queued.DeliveryIds.Should().ContainSingle();
        (await PostAsync<CommunicationQueuedDto>(client, "send", statement.Confirmation)).Should().BeEquivalentTo(queued);
        (await outbox.GetHealthAsync("communications.email", ct)).PendingCount.Should().Be(2);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Conflict)]
    [InlineData(true, HttpStatusCode.NotFound)]
    public async Task Cleanup_that_wins_during_storage_read_prevents_binding_a_deleted_file(
        bool resend, HttpStatusCode expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease,
            await SeedLeaseAsync(factory));
        var prepared = await PrepareStatementAsync(test, target);
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var cleanup = services.GetRequiredService<ICommunicationMaintenanceRepository>();
        const string consumer = "communications.email";
        var path = "send";
        object request = prepared.Confirmation;
        if (resend)
        {
            var original = await PostAsync<CommunicationQueuedDto>(test, path, request);
            var delivery = original.DeliveryIds.Single();
            await FailDeliveryAsync(services, delivery, ct);
            path = $"deliveries/{delivery}/resend";
            var preview = await PostAsync<CommunicationPreviewDto>(test, $"{path}-preview", new { });
            request = new ResendCommunicationDto(preview.Confirmation, Guid.NewGuid());
        }

        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.BeforeRead = () =>
        {
            reading.TrySetResult();
            return resume.Task.WaitAsync(ct);
        };

        var sending = test.PostAsJsonAsync($"{Root}/{path}", request, Json, ct);
        try
        {
            await reading.Task.WaitAsync(ct);
            var future = DateTime.UtcNow.AddDays(366);
            if (resend)
            {
                var count = await uow.ExecuteInUowTransactionAsync(token =>
                    cleanup.PruneAsync(future.AddDays(-365), future, 1, token), ct);
                count.Should().Be(1);
                future = future.AddMinutes(11);
            }

            var claimed = await uow.ExecuteInUowTransactionAsync(token =>
                cleanup.ClaimFilesAsync(future.AddHours(-24), future, 10, token), ct);
            var file = claimed.Should().ContainSingle().Which;
            file.DeleteObject.Should().BeTrue();
            await uow.ExecuteInUowTransactionAsync(token => cleanup.ConfirmAsync([file.Id], token), ct);
            await storage.DeleteAsync(file.StorageKey, ct);
        }
        finally
        {
            resume.TrySetResult();
        }

        using var response = await sending;
        response.StatusCode.Should().Be(expected);
        var outbox = services.GetRequiredService<IOutboxEventRepository>();
        (await outbox.GetHealthAsync(consumer, ct)).PendingCount.Should().Be(0);
        (await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target))).Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Concurrent_confirmations_bind_the_snapshot_to_one_operation(bool sameKey)
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var client = CreateClient(factory, host);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease,
            await SeedLeaseAsync(factory));
        var prepared = await PrepareStatementAsync(client, target);
        var command = prepared.Confirmation;
        var other = sameKey ? command : command with { RequestId = Guid.NewGuid() };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var bothReading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        storage.BeforeRead = () =>
        {
            if (Interlocked.Increment(ref reads) == 2)
                bothReading.TrySetResult();

            return bothReading.Task.WaitAsync(ct);
        };

        var responses = await Task.WhenAll(client.PostAsJsonAsync($"{Root}/send", command, Json, ct),
            client.PostAsJsonAsync($"{Root}/send", other, Json, ct));
        using var first = responses[0];
        using var second = responses[1];
        var expected = new[] { HttpStatusCode.Accepted, sameKey ? HttpStatusCode.Accepted : HttpStatusCode.Conflict };
        responses.Select(x => x.StatusCode).Should().BeEquivalentTo(expected);
        var receipts = new List<CommunicationQueuedDto>();
        foreach (var response in responses.Where(x => x.IsSuccessStatusCode))
            receipts.Add((await response.Content.ReadFromJsonAsync<CommunicationQueuedDto>(Json, ct))!);

        receipts.Should().OnlyContain(x => x.OperationId == receipts[0].OperationId);
        var history = await PostAsync<CommunicationHistoryDto>(client, "history/search", new HistorySearchDto(target));
        var item = history.Items.Should().ContainSingle().Which;
        item.Id.Should().Be(receipts[0].DeliveryIds.Single());
        var detail = await client.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{item.Id}", Json, ct);
        var file = detail!.Files.Should().ContainSingle().Which;
        (await client.GetByteArrayAsync($"{Root}/attachments/{file.Id}/download", ct)).Should().Equal(prepared.Bytes);
    }
}
