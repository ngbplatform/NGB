using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NGB.Application.Abstractions.Services;
using NGB.Attachments;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Definitions.Communications;
using NGB.Persistence.AuditLog;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.Persistence.Security;
using NGB.Persistence.UnitOfWork;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using NGB.Testing.Communications;
using Xunit;
using static NGB.PropertyManagement.Api.IntegrationTests.Communications.CommunicationLeaseSeed;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

[Collection(PmIntegrationCollection.Name)]
public sealed partial class BusinessCommunicationTests(PmIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Root = "/api/communications";
    private static readonly JsonSerializerOptions Json = CreateJson();

    public Task InitializeAsync() => fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Removing_scenarios_keeps_history_only_for_records_with_visible_deliveries()
    {
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, new SnapshotStorage());
        using var sender = CreateClient(factory, host);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease,
            await SeedLeaseAsync(factory));
        var other = target with { Id = await SeedLeaseAsync(factory, "102") };

        await using var retired = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<CommunicationDefinition>();
            services.RemoveAll<ICommunicationScenario>();
            services.RemoveAll<ICommunicationWorkbook>();
        }));
        using var reader = CreateClient(factory, retired);

        (await CapabilitiesAsync(sender, target)).CanViewHistory.Should().BeTrue();
        (await CapabilitiesAsync(reader, target)).CanViewHistory.Should().BeFalse();
        (await RecordTypesAsync(sender)).Should().Equal(target.TypeCode);
        (await RecordTypesAsync(reader)).Should().BeEmpty();

        var statement = await QueueStatementAsync(sender, target);
        var capabilities = await CapabilitiesAsync(reader, target);
        capabilities.Scenarios.Should().BeEmpty();
        capabilities.CanViewHistory.Should().BeTrue();
        (await CapabilitiesAsync(reader, other)).CanViewHistory.Should().BeFalse();

        var page = await PostAsync<CommunicationHistoryDto>(reader, "history/search", new HistorySearchDto(target));
        page.Items.Should().ContainSingle().Which.Id.Should().Be(statement.Queued.DeliveryIds.Single());

        using var viewer = CreateClient(factory, retired);
        using var identity = factory.CreateAuthenticatedClient(user: PmKeycloakTestUsers.Viewer);
        viewer.DefaultRequestHeaders.Authorization = identity.DefaultRequestHeaders.Authorization;
        var subject = new JwtSecurityTokenHandler().ReadJwtToken(viewer.DefaultRequestHeaders.Authorization!.Parameter).Subject;
        await using var scope = retired.Services.CreateAsyncScope();
        var role = new CommunicationTestRole(scope.ServiceProvider, subject);
        var permissions = OperatorPermissions(target);

        await role.GrantAsync(permissions);
        (await CapabilitiesAsync(viewer, target)).CanViewHistory.Should().BeFalse();
        (await RecordTypesAsync(viewer)).Should().BeEmpty();
        await role.GrantAsync([.. permissions, NgbSystemPermissions.CommunicationsViewAll]);
        (await CapabilitiesAsync(viewer, target)).CanViewHistory.Should().BeTrue();
        (await RecordTypesAsync(viewer)).Should().Equal(target.TypeCode);

        static async Task<string[]> RecordTypesAsync(HttpClient client)
        {
            var search = new HistorySearchDto(Search: "no matching subject");
            var page = await PostAsync<CommunicationHistoryDto>(client, "history/search", search);
            page.Items.Should().BeEmpty();
            return page.Options!.RecordTypes.Select(x => x.Value).ToArray();
        }
    }

    [Fact]
    public async Task Preview_send_history_and_resend_use_the_confirmed_snapshot()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var id = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, id);
        var statement = await QueueStatementAsync(test, target);
        var queued = statement.Queued;
        var deliveryId = queued.DeliveryIds.Single();
        var page = await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target));
        page.Items.Should().ContainSingle().Which.Id.Should().Be(deliveryId);
        page.Items.Single().Source.Should().Be("BusinessObject");
        page.Options!.RecordTypes.Should().ContainSingle(x => x.Value == target.TypeCode && x.Label == "Lease");
        page.Options.Sources.Should().ContainSingle(x => x.Value == "BusinessObject" && x.Label == "Business Record");
        page.Options.Statuses.Should().ContainSingle(x => x.Value == "RetryScheduled" && x.Label == "Retry Scheduled");

        await using var scope = host.Services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var repository = scope.ServiceProvider.GetRequiredService<IDeliveryRepository>();
        var provider = scope.ServiceProvider.GetRequiredService<CommunicationProvider>();
        var reader = scope.ServiceProvider.GetRequiredService<ICommunicationHealthReader>();
        var withoutFiles = provider with { AllowsAttachments = false };
        var other = new CommunicationProvider(NotificationDeliveryChannel.Sms, "test", "notifications");
        var blocked = (await reader.ReadAsync([withoutFiles], DateTime.UtcNow, default)).Single();
        blocked.Blocked.Should().Be(1);
        blocked.Ready.Should().Be(0);
        var mixed = (await reader.ReadAsync([provider, other], DateTime.UtcNow, default)).Single();
        mixed.Blocked.Should().Be(0);
        mixed.Ready.Should().Be(1);

        var claims = await uow.ExecuteInUowTransactionAsync(ct =>
            repository.ClaimAsync(provider, "communications.email", 10, DateTime.UtcNow, ct));
        var claim = claims.Should().ContainSingle().Which;
        claim.Files.Should().ContainSingle();
        await uow.ExecuteInUowTransactionAsync(ct =>
            repository.FinishAsync(claim, "communications.email", new DeliveryResult(DeliveryStatus.Failed,
                "invalid_snapshot", null, false, true), DateTime.UtcNow, ct));

        var retry = await PostAsync<CommunicationPreviewDto>(test, $"deliveries/{deliveryId}/resend-preview", new { });
        retry.Recipients.Should().BeEquivalentTo(statement.Preview.Recipients);
        var duplicate = await PostAsync<CommunicationQueuedDto>(test, $"deliveries/{deliveryId}/resend",
            new ResendCommunicationDto(retry.Confirmation, Guid.NewGuid()));
        duplicate.OperationId.Should().NotBe(queued.OperationId);
        var details = await test.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{duplicate.DeliveryIds.Single()}", Json);
        details!.ResendOf.Should().Be(deliveryId);
        var copy = await test.GetByteArrayAsync($"{Root}/attachments/{details.Files.Single().Id}/download");
        copy.Should().Equal(statement.Bytes);

        var maintenance = scope.ServiceProvider.GetRequiredService<ICommunicationMaintenanceRepository>();
        var now = DateTime.UtcNow;
        (await PruneAsync()).Should().Be(0);
        now = now.AddDays(366);
        (await PruneAsync()).Should().Be(1);
        (await ClaimFilesAsync()).Should().BeEmpty();
        now = now.AddMinutes(11);
        var shared = (await ClaimFilesAsync()).Should().ContainSingle().Which;
        shared.DeleteObject.Should().BeFalse();
        await uow.ExecuteInUowTransactionAsync(ct => maintenance.ConfirmAsync([shared.Id], ct));
        (await test.GetByteArrayAsync($"{Root}/attachments/{details.Files.Single().Id}/download")).Should().Equal(statement.Bytes);

        var pending = await uow.ExecuteInUowTransactionAsync(ct =>
            repository.ClaimAsync(provider, "communications.email", 10, now, ct));
        pending.Should().ContainSingle().Which.Id.Should().Be(duplicate.DeliveryIds.Single());
        (await PruneAsync()).Should().Be(0);
        await uow.ExecuteInUowTransactionAsync(ct =>
            repository.FinishAsync(pending.Single(), "communications.email", new DeliveryResult(DeliveryStatus.Failed,
                "invalid_snapshot", null, false, true), now, ct));
        (await PruneAsync()).Should().Be(0);
        now = now.AddDays(366);
        (await PruneAsync()).Should().Be(1);
        now = now.AddMinutes(11);
        var last = (await ClaimFilesAsync()).Should().ContainSingle().Which;
        last.DeleteObject.Should().BeTrue();
        last.StorageKey.Should().Be(shared.StorageKey);
        (await ClaimFilesAsync()).Should().BeEmpty();
        now = now.AddMinutes(11);
        (await ClaimFilesAsync()).Should().ContainSingle().Which.Should().Be(last);
        await storage.DeleteAsync(last.StorageKey, default);
        await uow.ExecuteInUowTransactionAsync(ct => maintenance.ConfirmAsync([last.Id], ct));
        (await ClaimFilesAsync()).Should().BeEmpty();

        Task<int> PruneAsync()
            => uow.ExecuteInUowTransactionAsync(ct => maintenance.PruneAsync(now.AddDays(-365), now, 1, ct));

        Task<IReadOnlyList<SnapshotDeletion>> ClaimFilesAsync()
            => uow.ExecuteInUowTransactionAsync(ct => maintenance.ClaimFilesAsync(now.AddHours(-24), now, 1, ct));
    }

    [Fact]
    public async Task Unknown_requires_fresh_confirmation_if_the_address_changes_and_keeps_the_original_snapshot()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var id = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, id);
        var statement = await QueueStatementAsync(test, target);
        var deliveryId = statement.Queued.DeliveryIds.Single();

        await using var scope = host.Services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var repository = scope.ServiceProvider.GetRequiredService<IDeliveryRepository>();
        var provider = scope.ServiceProvider.GetRequiredService<CommunicationProvider>();
        var claims = await uow.ExecuteInUowTransactionAsync(ct =>
            repository.ClaimAsync(provider, "communications.email", 10, DateTime.UtcNow, ct));
        var claim = claims.Should().ContainSingle().Which;
        claim.Files.Should().ContainSingle();
        (await uow.ExecuteInUowTransactionAsync(ct => repository.BeginTransmissionAsync(
            claim, "communications.email", DateTime.UtcNow, ct))).Should().BeTrue();
        (await uow.ExecuteInUowTransactionAsync(ct => repository.FinishAsync(
            claim, "communications.email", new DeliveryResult(DeliveryStatus.Unknown,
                "handoff_unknown", null, true, true), DateTime.UtcNow, ct))).Should().BeTrue();

        var unknown = await test.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{deliveryId}", Json);
        unknown!.Item.Status.Should().Be("Unknown");
        unknown.Item.Attempts.Should().Be(1);
        unknown.CanResend.Should().BeTrue();
        var path = $"deliveries/{deliveryId}/resend";
        var stale = await PostAsync<CommunicationPreviewDto>(test, $"{path}-preview", new { });
        stale.Recipients.Should().BeEquivalentTo(statement.Preview.Recipients);

        var catalogs = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        await catalogs.UpdateAsync(PropertyManagementCodes.Party, statement.RecipientId,
            Payload(new { display = "Tenant", email = "new@example.org", is_tenant = true }), default);

        using var refused = await test.PostAsJsonAsync($"{Root}/{path}",
            new ResendCommunicationDto(stale.Confirmation, Guid.NewGuid()), Json);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target)))
            .Items.Should().ContainSingle().Which.Status.Should().Be("Unknown");
        var fresh = await PostAsync<CommunicationPreviewDto>(test, $"{path}-preview", new { });
        fresh.PreviousAddress.Should().Be("tenant@example.org");
        fresh.PreviousSender.Should().Be("sender@example.org");
        fresh.Recipients.Single().Address.Should().Be("new@example.org");
        fresh.Recipients.Single().Html.Should().Be(statement.Preview.Recipients.Single().Html);
        fresh.Confirmation.Should().NotBe(stale.Confirmation);
        var command = new ResendCommunicationDto(fresh.Confirmation, Guid.NewGuid());
        var duplicate = await PostAsync<CommunicationQueuedDto>(test, path, command);
        (await PostAsync<CommunicationQueuedDto>(test, path, command)).Should().BeEquivalentTo(duplicate);
        duplicate.OperationId.Should().NotBe(statement.Queued.OperationId);
        var details = await test.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{duplicate.DeliveryIds.Single()}", Json);
        details!.ResendOf.Should().Be(deliveryId);
        details.Item.Address.Should().Be("new@example.org");
        details.CanResend.Should().BeFalse();
        var copy = await test.GetByteArrayAsync($"{Root}/attachments/{details.Files.Single().Id}/download");
        copy.Should().Equal(statement.Bytes);

        var claimsAfter = await uow.ExecuteInUowTransactionAsync(ct =>
            repository.ClaimAsync(provider, "communications.email", 10, DateTime.UtcNow.AddDays(90), ct));
        claimsAfter.Should().ContainSingle().Which.Id.Should().Be(duplicate.DeliveryIds.Single());
        var original = await test.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{deliveryId}", Json);
        original.Should().BeEquivalentTo(unknown);
    }

    [Fact]
    public async Task History_binds_the_cursor_to_filters_and_direction_through_a_concurrent_insert()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var id = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, id);
        var statement = await QueueStatementAsync(test, target);
        var deliveryId = statement.Queued.DeliveryIds.Single();

        using var reuse = await test.PostAsJsonAsync($"{Root}/send",
            statement.Confirmation with { RequestId = Guid.NewGuid() }, Json);
        reuse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var reminder = await PostAsync<PreparedCommunicationDto>(test, "prepare",
            new PrepareCommunicationDto(target, "pm.payment_reminder"));
        var tenant = reminder.Recipients.Should().ContainSingle().Which;
        tenant.Message.Should().Contain("100.00 USD").And.NotContain("PRIVATE-MEMO-1842");

        var withoutFile = new PreviewCommunicationDto(new PrepareCommunicationDto(target, "pm.payment_reminder"),
            reminder.Version, [new RecipientEditDto(tenant.RecipientId, null, null, tenant.Subject, tenant.Message)], [], null);
        var nextPreview = await PostAsync<CommunicationPreviewDto>(test, "preview", withoutFile);
        var confirmation = new ConfirmCommunicationDto(withoutFile, nextPreview.Confirmation, Guid.NewGuid());
        var ids = new List<Guid> { deliveryId };
        for (var i = 1; i < 51; i++)
        {
            var result = await PostAsync<CommunicationQueuedDto>(test, "send",
                confirmation with { RequestId = Guid.NewGuid() });
            ids.Add(result.DeliveryIds.Single());
        }

        var filter = new HistorySearchDto(target, Status: "Queued", Channel: "Email", Source: "BusinessObject",
            Sender: "sender@example.org", Search: "TENANT@example", Provider: "smtp");
        var first = await PostAsync<CommunicationHistoryDto>(test, "history/search", filter);
        first.Items.Select(x => x.Id).Should().Equal(ids.AsEnumerable().Reverse().Take(50));
        first.NextCursor.Should().NotBeNull();

        var newOne = await PostAsync<CommunicationQueuedDto>(test, "send",
            confirmation with { RequestId = Guid.NewGuid() });
        var next = filter with { Cursor = first.NextCursor };
        var second = await PostAsync<CommunicationHistoryDto>(test, "history/search", next);
        second.Items.Should().ContainSingle().Which.Id.Should().Be(deliveryId);
        second.NextCursor.Should().BeNull();

        var ascending = filter with { Ascending = true };
        var earliest = await PostAsync<CommunicationHistoryDto>(test, "history/search", ascending);
        earliest.Items.Select(x => x.Id).Should().Equal(ids.Take(50));
        var last = await PostAsync<CommunicationHistoryDto>(test, "history/search",
            ascending with { Cursor = earliest.NextCursor });
        last.Items.Select(x => x.Id).Should().Equal(ids.Last(), newOne.DeliveryIds.Single());
        last.NextCursor.Should().BeNull();

        var date = earliest.Items[1].CreatedAtUtc;
        var day = filter with { FromUtc = earliest.Items[0].CreatedAtUtc, UntilUtc = date, Template = earliest.Items[0].Template };
        (await PostAsync<CommunicationHistoryDto>(test, "history/search", day))
            .Items.Should().ContainSingle().Which.Id.Should().Be(deliveryId);
        (await PostAsync<CommunicationHistoryDto>(test, "history/search",
            day with { HasFiles = false })).Items.Should().BeEmpty();
        (await PostAsync<CommunicationHistoryDto>(test, "history/search",
            day with { Provider = "different" })).Items.Should().BeEmpty();
        (await PostAsync<CommunicationHistoryDto>(test, "history/search",
            day with { Template = "different" })).Items.Should().BeEmpty();
        (await PostAsync<CommunicationHistoryDto>(test, "history/search",
            filter with { Sender = new string('x', 512) })).Items.Should().BeEmpty();

        foreach (var invalid in new[]
        {
            next with { Search = "different" },
            next with { Ascending = true },
            next with { Target = null },
            next with { Cursor = new string('X', 513) },
            filter with { Status = "1" },
            filter with { Source = "invalid" },
            filter with { UntilUtc = date, FromUtc = date },
            filter with { Cursor = "bnVsbA==" },
            filter with { Cursor = "YWJj" },
            filter with { Sender = new string('x', 513) },
            filter with { Search = new string('x', 257) }
        })
        {
            using var denied = await test.PostAsJsonAsync($"{Root}/history/search", invalid, Json);
            denied.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task Snapshot_failures_have_safe_errors_and_do_not_enqueue_a_delivery()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var id = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, id);
        var (_, _, confirmation, _) = await PrepareStatementAsync(test, target);
        var file = confirmation.Request.GeneratedFileId;

        const string sensitive = "private-storage-key";
        const string missing = "ngb.communications.snapshot_not_found";
        const string invalid = "ngb.communications.invalid_snapshot";
        const string unavailable = "attachments.storage_unavailable";

        await VerifyAsync(new CommunicationSnapshotNotFoundException(), HttpStatusCode.NotFound, missing);
        await VerifyAsync(new InvalidCommunicationSnapshotException(), HttpStatusCode.BadRequest, invalid);
        await VerifyAsync(new AttachmentStorageUnavailableException(), HttpStatusCode.ServiceUnavailable, unavailable);
        await VerifyAsync(new FileNotFoundException(sensitive), HttpStatusCode.NotFound, missing);
        await VerifyAsync(new InvalidDataException(sensitive), HttpStatusCode.BadRequest, invalid);
        await VerifyAsync(new EndOfStreamException(sensitive), HttpStatusCode.BadRequest, invalid);
        await VerifyAsync(new IOException(sensitive), HttpStatusCode.ServiceUnavailable, unavailable);

        var page = await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target));
        page.Items.Should().BeEmpty();

        storage.BeforeRead = null;
        var queued = await PostAsync<CommunicationQueuedDto>(test, "send", confirmation);
        queued.DeliveryIds.Should().ContainSingle();

        async Task VerifyAsync(Exception failure, HttpStatusCode expected, string code)
        {
            storage.BeforeRead = () => throw failure;

            using var download = await test.GetAsync($"{Root}/attachments/{file}/download");
            await AssertErrorAsync(download, expected, code);

            using var send = await test.PostAsJsonAsync($"{Root}/send", confirmation, Json);
            await AssertErrorAsync(send, expected, code);
        }

        static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode expected, string code)
        {
            response.StatusCode.Should().Be(expected);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().NotContain(sensitive);
            using var problem = JsonDocument.Parse(body);
            problem.RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be(code);
        }
    }

    [Fact]
    public async Task Invalid_requests_never_enqueue_a_message_or_expose_a_different_snapshot()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var id = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, id);
        var capabilities = await CapabilitiesAsync(test, target);
        capabilities.CanViewHistory.Should().BeTrue();
        capabilities.Scenarios.Should().OnlyContain(x => x.Channel == "Email" && x.AllowsAttachments && !x.CustomRecipient
            && x.AddressInputType == "email" && x.SubjectLabel == "Subject");
        capabilities.Scenarios.Should().BeEquivalentTo(new[]
        {
            new { Code = "pm.tenant_statement", RequiresPeriod = true, GeneratedFile = true, GeneratedFileRequired = true },
            new { Code = "pm.payment_reminder", RequiresPeriod = false, GeneratedFile = false, GeneratedFileRequired = false }
        });

        var scenario = new PrepareCommunicationDto(target, "pm.tenant_statement", new(2026, 2, 1), new(2026, 6, 30));
        foreach (var invalid in new[]
        {
            scenario with { Definition = "not.registered" },
            scenario with { Target = target with { Kind = BusinessObjectKind.CatalogItem } },
            scenario with { Target = target with { TypeCode = PropertyManagementCodes.Party } },
            scenario with { From = null },
            scenario with { To = null },
            scenario with { From = scenario.To, To = scenario.From }
        })
        {
            await RejectAsync("prepare", invalid, HttpStatusCode.BadRequest);
        }

        await RejectAsync("attachments/generate", scenario with { From = null, To = null }, HttpStatusCode.BadRequest);
        var prepared = await PostAsync<PreparedCommunicationDto>(test, "prepare", scenario);
        var recipient = prepared.Recipients.Single();
        var edit = new RecipientEditDto(recipient.RecipientId, null, "untrusted@example.org", recipient.Subject, recipient.Message);
        var file = await PostAsync<CommunicationFileDto>(test, "attachments/generate", scenario);
        var draft = new PreviewCommunicationDto(scenario, prepared.Version, [edit], [], file.Id);
        var preview = await PostAsync<CommunicationPreviewDto>(test, "preview", draft);
        preview.Recipients.Should().ContainSingle().Which.Address.Should().Be("tenant@example.org");

        await RejectAsync("preview", draft with { GeneratedFileId = null }, HttpStatusCode.BadRequest);
        await RejectAsync("preview", draft with { GeneratedFileId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await RejectAsync("preview", draft with { Attachments = [file.Id, file.Id] }, HttpStatusCode.BadRequest);
        await RejectAsync("preview", draft with { Version = "stale" }, HttpStatusCode.Conflict);
        await RejectAsync("preview", draft with { Recipients = [edit with { RecipientId = null }] }, HttpStatusCode.Forbidden);
        var other = scenario with { From = scenario.From!.Value.AddDays(1) };
        var next = await PostAsync<PreparedCommunicationDto>(test, "prepare", other);
        await RejectAsync("preview", draft with { Scenario = other, Version = next.Version }, HttpStatusCode.Conflict);

        var confirmation = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());
        await RejectAsync("send", confirmation with { RequestId = Guid.Empty }, HttpStatusCode.BadRequest);
        await RejectAsync("send", confirmation with { Confirmation = "short" }, HttpStatusCode.BadRequest);
        storage.CorruptSnapshot();
        await RejectAsync("send", confirmation, HttpStatusCode.BadRequest);

        using var broken = await test.GetAsync($"{Root}/attachments/{file.Id}/download");
        broken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var missing = await test.GetAsync($"{Root}/attachments/{Guid.NewGuid()}/download");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var page = await PostAsync<CommunicationHistoryDto>(test, "history/search", new HistorySearchDto(target));
        page.Items.Should().BeEmpty();
        await using var scope = host.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        (await outbox.GetHealthAsync("communications.email", default)).PendingCount.Should().Be(0);

        async Task RejectAsync(string path, object request, HttpStatusCode expected)
        {
            using var response = await test.PostAsJsonAsync($"{Root}/{path}", request, Json);
            response.StatusCode.Should().Be(expected, "the {0} request must be rejected", path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_rechecks_the_account_and_permission_version_after_storage_io(bool deactivate)
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var test = CreateClient(factory, host);
        var leaseId = await SeedLeaseAsync(factory);

        await using var account = factory.Services.CreateAsyncScope();
        var users = account.ServiceProvider.GetRequiredService<IPlatformUserRepository>();
        var versions = account.ServiceProvider.GetRequiredService<IUserAccessVersionRepository>();
        var adminUow = account.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var token = test.DefaultRequestHeaders.Authorization!.Parameter;
        var subject = new JwtSecurityTokenHandler().ReadJwtToken(token).Subject;
        var userId = await adminUow.ExecuteInUowTransactionAsync(ct =>
            users.UpsertAsync(subject, "pm-admin@example.test", "Admin", true, ct));

        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, leaseId);
        var scenario = new PrepareCommunicationDto(target, "pm.tenant_statement", new(2026, 2, 1), new(2026, 6, 30));
        var prepared = await PostAsync<PreparedCommunicationDto>(test, "prepare", scenario);
        var recipient = prepared.Recipients.Single();
        var file = await PostAsync<CommunicationFileDto>(test, "attachments/generate", scenario);
        var edit = new RecipientEditDto(recipient.RecipientId, null, null, recipient.Subject, recipient.Message);
        var draft = new PreviewCommunicationDto(scenario, prepared.Version, [edit], [], file.Id);
        var preview = await PostAsync<CommunicationPreviewDto>(test, "preview", draft);
        var confirmation = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());

        // A separate scope commits the revocation while Send is waiting for the snapshot.
        storage.BeforeRead = async () =>
        {
            await adminUow.ExecuteInUowTransactionAsync(async ct =>
            {
                if (deactivate)
                    await users.SetActiveAsync(userId, false, ct);
                else
                    await versions.IncrementAsync(userId, ct);
            });
            storage.BeforeRead = null;
        };

        using var blocked = await test.PostAsJsonAsync($"{Root}/send", confirmation, Json);
        storage.BeforeRead.Should().BeNull();
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await users.GetByIdAsync(userId))!.IsActive.Should().Be(!deactivate);
        var outbox = account.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        (await outbox.GetHealthAsync("communications.email", default)).PendingCount.Should().Be(0);

        if (deactivate)
            await adminUow.ExecuteInUowTransactionAsync(ct => users.SetActiveAsync(userId, true, ct));

        var queued = await PostAsync<CommunicationQueuedDto>(test, "send", confirmation);
        queued.DeliveryIds.Should().ContainSingle();
    }

    private sealed record QueuedStatement(
        Guid RecipientId,
        CommunicationPreviewDto Preview,
        ConfirmCommunicationDto Confirmation,
        CommunicationQueuedDto Queued,
        byte[] Bytes);

    private static async Task<QueuedStatement> QueueStatementAsync(HttpClient test, BusinessObjectRef target)
    {
        var (recipient, preview, confirmation, bytes) = await PrepareStatementAsync(test, target);
        var queued = await PostAsync<CommunicationQueuedDto>(test, "send", confirmation);
        (await PostAsync<CommunicationQueuedDto>(test, "send", confirmation)).Should().BeEquivalentTo(queued);
        return new QueuedStatement(recipient, preview, confirmation, queued, bytes);
    }

    private static async Task<(Guid Recipient, CommunicationPreviewDto Preview, ConfirmCommunicationDto Confirmation, byte[] Bytes)>
        PrepareStatementAsync(HttpClient test, BusinessObjectRef target)
    {
        var scenario = new PrepareCommunicationDto(target, "pm.tenant_statement", new(2026, 2, 1), new(2026, 6, 30));
        var prepared = await PostAsync<PreparedCommunicationDto>(test, "prepare", scenario);
        var recipient = prepared.Recipients.Should().ContainSingle().Which;
        recipient.Address.Should().Be("tenant@example.org");
        prepared.Manual.Should().BeNull();

        var file = await PostAsync<CommunicationFileDto>(test, "attachments/generate", scenario);
        var bytes = await test.GetByteArrayAsync($"{Root}/attachments/{file.Id}/download");
        using var workbook = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        workbook.Entries.Should().Contain(x => x.FullName == "xl/worksheets/sheet1.xml");
        foreach (var entry in workbook.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            (await reader.ReadToEndAsync()).Should().NotContain("PRIVATE-MEMO-1842");
        }

        var edit = new RecipientEditDto(recipient.RecipientId, null, null, recipient.Subject, "Hello <script>\n{{Message}}");
        var draft = new PreviewCommunicationDto(scenario, prepared.Version, [edit], [], file.Id);
        var preview = await PostAsync<CommunicationPreviewDto>(test, "preview", draft);
        preview.Recipients.Single().Html.Should().Contain("&lt;script&gt;").And.NotContain("<script>");
        var confirmation = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());
        var tampered = confirmation with { Request = draft with { Recipients = [edit with { Subject = "Changed" }] } };
        using var conflict = await test.PostAsJsonAsync($"{Root}/send", tampered, Json);
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict);

        return (recipient.RecipientId!.Value, preview, confirmation, bytes);
    }

    private static async Task<CommunicationCapabilitiesDto> CapabilitiesAsync(HttpClient client, BusinessObjectRef target)
    {
        var url = $"{Root}/capabilities?kind={target.Kind}&typeCode={target.TypeCode}&objectId={target.Id}";
        return (await client.GetFromJsonAsync<CommunicationCapabilitiesDto>(url, Json))!;
    }

    private static async Task<T> PostAsync<T>(HttpClient test, string path, object request)
    {
        using var response = await test.PostAsJsonAsync($"{Root}/{path}", request, Json);
        response.IsSuccessStatusCode.Should().BeTrue("{0} returned {1}", path, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static WebApplicationFactory<Program> WithStorage(PmApiFactory factory, SnapshotStorage storage)
        => factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ICommunicationSnapshotStorage>(storage);
            services.AddSingleton<ISealedAttachmentReader>(storage);
        }));

    private static HttpClient CreateClient(PmApiFactory factory, WebApplicationFactory<Program> host)
    {
        using var client = factory.CreateClient();
        var test = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        test.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        return test;
    }

    private PmApiFactory CreateFactory(bool attachments = false)
        => new(fixture, new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true",
            ["FeatureManagement:Attachments"] = attachments.ToString(),
            ["Communications:Smtp:Host"] = "smtp.invalid",
            ["Communications:Smtp:Anonymous"] = "true",
            ["Communications:Email:FromAddress"] = "sender@example.org"
        });

    private sealed class SnapshotStorage : ICommunicationSnapshotStorage, ISealedAttachmentReader
    {
        private readonly Dictionary<string, byte[]> _bytes = [];

        public Func<Task>? BeforeRead { get; set; }

        public void CorruptSnapshot()
        {
            var content = _bytes.Values.Single();
            content[0] ^= 1;
        }

        public async Task WriteAsync(string key, Stream source, long length, CancellationToken ct)
        {
            using var copy = new MemoryStream();
            await source.CopyToAsync(copy, ct);
            _bytes.Add(key, copy.ToArray());
        }

        public async Task<Stream> OpenReadAsync(string key, long length, CancellationToken ct)
        {
            var bytes = _bytes[key];
            if (BeforeRead is not null)
                await BeforeRead();

            return new MemoryStream(bytes, false);
        }

        public Task DeleteAsync(string key, CancellationToken ct)
        {
            _bytes.Remove(key);
            return Task.CompletedTask;
        }
    }

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
