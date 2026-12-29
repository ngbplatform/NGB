using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Attachments;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Persistence.Attachments;
using NGB.Persistence.AuditLog;
using NGB.Persistence.Communications;
using NGB.Persistence.Documents;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.UnitOfWork;
using NGB.Testing.Communications;
using NGB.Tools.Exceptions;
using Xunit;
using static NGB.PropertyManagement.Api.IntegrationTests.Communications.CommunicationLeaseSeed;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class BusinessCommunicationTests
{
    [Fact]
    public async Task Selected_files_use_one_metadata_query_and_one_full_document_read_per_phase()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory(attachments: true);
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, await SeedLeaseAsync(factory));
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var repository = services.GetRequiredService<IAttachmentRepository>();
        var uow = services.GetRequiredService<IUnitOfWork>();
        var rows = await SeedFilesAsync(services, storage, target, 10);
        var ids = rows.Select(x => x.Id).OrderDescending().ToArray();
        var foreign = (await SeedFilesAsync(services, storage, target with { Id = Guid.NewGuid() }, 1)).Single();
        var unlocked = () => repository.GetByIdsAsync(target, ids, true, default);
        await unlocked.Should().ThrowAsync<NgbInvariantViolationException>();

        using var reads = new CommunicationReadCounter();
        test.DefaultRequestHeaders.Add("traceparent", reads.TraceParent);
        await uow.ExecuteInUowTransactionAsync(async ct =>
        {
            foreach (var forUpdate in new[] { false, true })
            {
                var before = reads.Commands;
                var result = await repository.GetByIdsAsync(target, [.. ids, foreign.Id, ids[0]], forUpdate, ct);
                result.Keys.Should().BeEquivalentTo(ids);
                (reads.Commands - before).Should().Be(1);
            }
        });

        var draft = await PrepareReminderAsync(test, target, ids);
        using var invalid = await test.PostAsJsonAsync($"{Root}/preview", draft with { Attachments = [ids[0], foreign.Id] }, Json);
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var single = draft with { Attachments = [ids[0]] };
        await PostAsync<CommunicationPreviewDto>(test, "preview", single);
        var start = reads.Commands;
        await PostAsync<CommunicationPreviewDto>(test, "preview", single);
        var oneFile = reads.Commands - start;
        oneFile.Should().BePositive();

        var documents = reads.Documents;
        start = reads.Commands;
        var preview = await PostAsync<CommunicationPreviewDto>(test, "preview", draft);
        (reads.Commands - start).Should().Be(oneFile);
        (reads.Documents - documents).Should().Be(1);
        preview.Files.Select(x => x.Id).Should().Equal(ids.Order());

        var confirmation = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());
        var queued = await PostAsync<CommunicationQueuedDto>(test, "send", confirmation);
        (reads.Documents - documents).Should().Be(3);
        (await PostAsync<CommunicationQueuedDto>(test, "send", confirmation)).Should().BeEquivalentTo(queued);
        var history = await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target));
        history.Items.Should().ContainSingle();
        (reads.Documents - documents).Should().Be(3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_rechecks_the_document_and_selected_files_after_reading_storage(bool changeDocument)
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory(attachments: true);
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, await SeedLeaseAsync(factory));
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var row = (await SeedFilesAsync(services, storage, target, 1)).Single();
        var draft = await PrepareReminderAsync(test, target, [row.Id]);
        var preview = await PostAsync<CommunicationPreviewDto>(test, "preview", draft);
        var confirmation = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());

        storage.BeforeRead = () => services.GetRequiredService<IUnitOfWork>().ExecuteInUowTransactionAsync(async ct =>
        {
            if (changeDocument)
            {
                var documents = services.GetRequiredService<IDocumentRepository>();
                await documents.GetForUpdateAsync(target.Id, ct);
                await documents.IncrementVersionAsync(target.Id, DateTime.UtcNow, ct);
            }
            else
            {
                var repository = services.GetRequiredService<IAttachmentRepository>();
                await repository.GetAsync(row.Id, true, ct);
                await repository.SaveAsync(row with
                {
                    Status = AttachmentStatus.Deleted,
                    DeletedAtUtc = DateTime.UtcNow,
                    DeletedByUserId = row.CreatedByUserId
                }, ct);
            }
        });

        using var response = await test.PostAsJsonAsync($"{Root}/send", confirmation, Json);
        response.StatusCode.Should().Be(changeDocument ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest);
        var page = await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target));
        page.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Notification_preferences_filter_by_user_code_and_channel_without_narrowing_the_settings_page()
    {
        await using var factory = CreateFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var repository = services.GetRequiredService<IDeliveryPreferenceRepository>();
        var users = services.GetRequiredService<IPlatformUserRepository>();
        const string code = "fixture.notice";
        const NotificationDeliveryChannel email = NotificationDeliveryChannel.Email;
        await services.GetRequiredService<IUnitOfWork>().ExecuteInUowTransactionAsync(async ct =>
        {
            var user = await users.UpsertAsync("first", "first@example.org", "First", true, ct);
            var other = await users.UpsertAsync("second", "second@example.org", "Second", true, ct);
            DeliverySetting[] updates =
            [
                new(user, code, email, false, 0),
                new(user, code, NotificationDeliveryChannel.Sms, true, 0),
                new(user, "fixture.other", email, true, 0),
                new(other, code, email, true, 0)
            ];
            (await repository.SaveAsync(updates, DateTime.UtcNow, ct)).Should().BeTrue();

            var selected = await repository.ReadForNotificationAsync([user], code, [email], ct);
            selected.Should().ContainSingle().Which.Should().Be(updates[0] with { Version = 1 });
            (await repository.ReadAsync([user], ct)).Should().HaveCount(3);
        });
    }

    private static async Task<PreviewCommunicationDto> PrepareReminderAsync(HttpClient test, BusinessObjectRef target, Guid[] ids)
    {
        var scenario = new PrepareCommunicationDto(target, "pm.payment_reminder");
        var prepared = await PostAsync<PreparedCommunicationDto>(test, "prepare", scenario);
        var recipient = prepared.Recipients.Single();
        var edit = new RecipientEditDto(recipient.RecipientId, null, null, recipient.Subject, recipient.Message);
        return new PreviewCommunicationDto(scenario, prepared.Version, [edit], ids);
    }

    private static async Task<AttachmentRecord[]> SeedFilesAsync(
        IServiceProvider services,
        SnapshotStorage storage,
        BusinessObjectRef target,
        int count)
    {
        var users = services.GetRequiredService<IPlatformUserRepository>();
        var attachments = services.GetRequiredService<IAttachmentRepository>();
        var now = DateTime.UtcNow;
        var rows = await services.GetRequiredService<IUnitOfWork>().ExecuteInUowTransactionAsync(async ct =>
        {
            var creator = await users.UpsertAsync("file-owner", "owner@example.org", "Owner", true, ct);
            var files = new AttachmentRecord[count];
            for (var i = 0; i < count; i++)
            {
                var id = Guid.CreateVersion7();
                files[i] = new AttachmentRecord(id, target, $"file-{i}.txt", "text/plain", 1, $"sealed/{id:N}",
                    $"upload/{id:N}", AttachmentStatus.Ready, now, creator, now.AddHours(1), now);
                await attachments.InsertAsync(files[i], ct);
            }

            return files;
        });

        foreach (var row in rows)
        {
            using var content = new MemoryStream([42]);
            await storage.WriteAsync(row.StorageObjectKey, content, row.SizeBytes, default);
        }

        return rows;
    }
}
