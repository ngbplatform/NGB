using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Configuration;
using NGB.Communications.Providers;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Runtime.UnitOfWork;
using NGB.Testing.Communications;
using NGB.Testing.Minio;
using Xunit;
using static NGB.PropertyManagement.Api.IntegrationTests.Communications.CommunicationLeaseSeed;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class BusinessCommunicationTests
{
    [Fact]
    public async Task Minio_outage_then_smtp_retry_and_resend_preserve_the_confirmed_workbook()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = timeout.Token;
        await using var storage = new MinioIntegrationFixture(communications: true);
        await storage.InitializeAsync();
        await using var endpoint = new MinioTestEndpoint(storage);
        await using var smtp = new CommunicationSmtpFixture();
        await using var factory = CreateMinioFactory(storage, endpoint.Endpoint);
        using var client = factory.CreateClient();
        var lease = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, lease);
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var documents = services.GetRequiredService<IDocumentService>();
        var before = await documents.GetByIdAsync(PropertyManagementCodes.Lease, lease, ct);
        var statement = await QueueStatementAsync(client, target);
        var unrelatedLease = await SeedLeaseAsync(factory, "102");
        await PostChargeAsync(factory, unrelatedLease);
        var id = statement.Queued.DeliveryIds.Single();
        var provider = services.GetRequiredService<CommunicationProvider>();
        var uow = services.GetRequiredService<IUnitOfWork>();
        var repo = services.GetRequiredService<IDeliveryRepository>();
        var now = DateTime.UtcNow;
        const string consumer = "communications.email";
        await using var lanes = new ServiceCollection()
            .AddSingleton(services.GetRequiredService<ICommunicationSnapshotStorage>())
            .AddSingleton<IEmailSender>(_ => smtp.CreateSender())
            .BuildServiceProvider();
        var dispatch = ActivatorUtilities.CreateInstance<CommunicationDispatch>(services, lanes);

        await storage.StopAsync(ct);
        await DeliverAsync(id, DeliveryStatus.RetryScheduled, "attachment_unavailable");
        smtp.Connections.Should().Be(0);
        var retry = await client.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{id}", Json, ct);
        retry!.Item.Attempts.Should().Be(0);
        (await ClaimAsync()).Should().BeEmpty();

        await storage.RestartAsync(ct);
        endpoint.Connect(storage);
        now = DateTime.UtcNow.AddMinutes(2);
        smtp.TemporaryFailure = true;
        await DeliverAsync(id, DeliveryStatus.RetryScheduled, "smtp_temporary");
        smtp.TemporaryFailure = false;
        now = DateTime.UtcNow.AddMinutes(4);
        await DeliverAsync(id, DeliveryStatus.Accepted, "accepted");
        var preview = await PostAsync<CommunicationPreviewDto>(client, $"deliveries/{id}/resend-preview", new { });
        var copy = await PostAsync<CommunicationQueuedDto>(client, $"deliveries/{id}/resend",
            new ResendCommunicationDto(preview.Confirmation, Guid.NewGuid()));
        await DeliverAsync(copy.DeliveryIds.Single(), DeliveryStatus.Accepted, "accepted");
        (await ClaimAsync()).Should().BeEmpty();

        var messages = smtp.Messages.ToArray();
        messages.Should().HaveCount(3).And.OnlyContain(x => x.Envelope == "tenant@example.org");
        messages[0].Message.MessageId.Should().Be(messages[1].Message.MessageId);
        messages[2].Message.MessageId.Should().NotBe(messages[1].Message.MessageId);
        foreach (var (_, message) in messages)
        {
            message.HtmlBody.Should().NotContain("PRIVATE-MEMO-1842").And.NotContain("<script>");
            message.TextBody.Should().NotContain("PRIVATE-MEMO-1842");
            var part = message.Attachments.OfType<MimePart>().Should().ContainSingle().Which;
            using var bytes = new MemoryStream();
            await part.Content!.DecodeToAsync(bytes, ct);
            bytes.ToArray().Should().Equal(statement.Bytes);
        }

        var after = await documents.GetByIdAsync(PropertyManagementCodes.Lease, lease, ct);
        after.Status.Should().Be(before.Status);
        after.Number.Should().Be(before.Number);
        var page = await PostAsync<CommunicationHistoryDto>(client, "history/search", new HistorySearchDto(target));
        page.Items.Should().HaveCount(2).And.OnlyContain(x => x.Status == "Accepted");
        page.Items.Single(x => x.Id == id).Attempts.Should().Be(2);

        Task<IReadOnlyList<DeliveryClaim>> ClaimAsync()
            => uow.ExecuteInUowTransactionAsync(token => repo.ClaimAsync(provider, consumer, 10, now, token), ct);

        async Task DeliverAsync(Guid expectedId, DeliveryStatus status, string reason)
        {
            var claim = (await ClaimAsync()).Should().ContainSingle().Which;
            claim.Id.Should().Be(expectedId);
            var result = await dispatch.SendAsync(claim, provider.Channel, new DeliveryOptions(),
                token => uow.ExecuteInUowTransactionAsync(inner =>
                    repo.BeginTransmissionAsync(claim, consumer, now, inner), token), ct);
            result.ReasonCode.Should().Be(reason);
            result.Status.Should().Be(status);
            (await uow.ExecuteInUowTransactionAsync(token =>
                repo.FinishAsync(claim, consumer, result, now, token), ct)).Should().BeTrue();
        }
    }

    [Fact]
    public async Task Access_changes_apply_to_details_files_and_resend_across_two_keycloak_users()
    {
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory();
        await using var host = WithStorage(factory, storage);
        using var owner = CreateClient(factory, host);
        using var viewer = CreateClient(factory, host);
        using var identity = factory.CreateAuthenticatedClient(user: PmKeycloakTestUsers.Viewer);
        viewer.DefaultRequestHeaders.Authorization = identity.DefaultRequestHeaders.Authorization;
        var subject = new JwtSecurityTokenHandler().ReadJwtToken(viewer.DefaultRequestHeaders.Authorization!.Parameter).Subject;
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var role = new CommunicationTestRole(services, subject);
        var lease = await SeedLeaseAsync(factory);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, lease);
        var permissions = OperatorPermissions(target);
        var export = new NgbPermissionKey(NgbResourceKinds.Report, PropertyManagementCodes.TenantStatement, NgbPermissionActions.Export);
        await role.GrantAsync([.. permissions, export]);
        var prepared = await PrepareStatementAsync(owner, target);
        using var forged = await viewer.PostAsJsonAsync($"{Root}/send", prepared.Confirmation, Json);
        forged.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var queued = await PostAsync<CommunicationQueuedDto>(owner, "send", prepared.Confirmation);
        var id = queued.DeliveryIds.Single();
        var path = $"{Root}/deliveries/{id}";
        var details = await owner.GetFromJsonAsync<DeliveryDetailsDto>(path, Json);
        var file = $"{Root}/attachments/{details!.Files.Single().Id}/download";
        (await PostAsync<CommunicationHistoryDto>(viewer, "history/search", new HistorySearchDto(target))).Items.Should().BeEmpty();
        using var hidden = await viewer.GetAsync(path);
        hidden.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var missing = await viewer.GetAsync(file);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

        await role.GrantAsync(NgbSystemPermissions.CommunicationsView, NgbSystemPermissions.CommunicationsViewAll);
        (await PostAsync<CommunicationHistoryDto>(viewer, "history/search", new HistorySearchDto())).Items.Should().BeEmpty();
        await role.GrantAsync([.. permissions, NgbSystemPermissions.CommunicationsViewAll]);
        var limited = await viewer.GetFromJsonAsync<DeliveryDetailsDto>(path, Json);
        limited!.Files.Should().BeEmpty();
        using var denied = await viewer.GetAsync(file);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await role.GrantAsync([.. permissions, NgbSystemPermissions.CommunicationsViewAll, export]);
        (await viewer.GetByteArrayAsync(file)).Should().Equal(prepared.Bytes);

        var provider = services.GetRequiredService<CommunicationProvider>();
        var uow = services.GetRequiredService<IUnitOfWork>();
        var repo = services.GetRequiredService<IDeliveryRepository>();
        const string consumer = "communications.email";
        var claims = await uow.ExecuteInUowTransactionAsync(ct => repo.ClaimAsync(provider, consumer, 1, DateTime.UtcNow, ct));
        var claim = claims.Should().ContainSingle().Which;
        claim.Id.Should().Be(id);
        var result = new DeliveryResult(DeliveryStatus.Failed, "invalid_snapshot", null, false, true);
        (await uow.ExecuteInUowTransactionAsync(ct => repo.FinishAsync(claim, consumer, result, DateTime.UtcNow, ct)))
            .Should().BeTrue();

        using var refused = await viewer.PostAsJsonAsync($"{path}/resend-preview", new { }, Json);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await role.GrantAsync([.. permissions, NgbSystemPermissions.CommunicationsViewAll, export, NgbSystemPermissions.CommunicationsResend]);
        var preview = await PostAsync<CommunicationPreviewDto>(viewer, $"deliveries/{id}/resend-preview", new { });
        await role.GrantAsync([.. permissions, NgbSystemPermissions.CommunicationsViewAll, export]);
        using var revoked = await viewer.PostAsJsonAsync($"{path}/resend",
            new ResendCommunicationDto(preview.Confirmation, Guid.NewGuid()), Json);
        revoked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PostAsync<CommunicationHistoryDto>(owner, "history/search", new HistorySearchDto(target))).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Revoking_send_blocks_new_requests_but_the_worker_retries_an_already_confirmed_reminder()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct = timeout.Token;
        await using var factory = CreateFactory();
        using var owner = factory.CreateClient();
        using var viewer = factory.CreateAuthenticatedClient(user: PmKeycloakTestUsers.Viewer);
        var subject = new JwtSecurityTokenHandler().ReadJwtToken(viewer.DefaultRequestHeaders.Authorization!.Parameter).Subject;
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, await SeedLeaseAsync(factory));
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var role = new CommunicationTestRole(services, subject);
        await role.GrantAsync(OperatorPermissions(target));
        var scenario = new PrepareCommunicationDto(target, "pm.payment_reminder");
        var prepared = await PostAsync<PreparedCommunicationDto>(viewer, "prepare", scenario);
        var recipient = prepared.Recipients.Single();
        var edit = new RecipientEditDto(recipient.RecipientId, null, null, recipient.Subject, recipient.Message);
        var draft = new PreviewCommunicationDto(scenario, prepared.Version, [edit], []);
        var preview = await PostAsync<CommunicationPreviewDto>(viewer, "preview", draft);
        var command = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());
        var queued = await PostAsync<CommunicationQueuedDto>(viewer, "send", command);
        var id = queued.DeliveryIds.Single();

        await role.GrantAsync();
        using var denied = await viewer.PostAsJsonAsync($"{Root}/send", command with { RequestId = Guid.NewGuid() }, Json, ct);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await using var smtp = new CommunicationSmtpFixture { TemporaryFailure = true };
        var provider = services.GetRequiredService<CommunicationProvider>();
        using var worker = CommunicationWorkerHost.Create(fixture.ConnectionString, provider, smtp);
        await worker.StartAsync(ct);
        try
        {
            (await WaitAsync("RetryScheduled")).Item.Attempts.Should().Be(1);
            smtp.TemporaryFailure = false;
            (await WaitAsync("Accepted")).Item.Attempts.Should().Be(2);
            smtp.Rejected.Should().Be(1);
            smtp.Accepted.Should().Be(1);
            smtp.Messages.Should().HaveCount(2).And.OnlyContain(x => x.Envelope == "tenant@example.org");
            foreach (var (_, message) in smtp.Messages)
            {
                message.MessageId.Should().Be($"{id:N}@example.org");
                message.TextBody.Should().Contain("100.00 USD").And.NotContain("PRIVATE-MEMO-1842");
                message.Attachments.Should().BeEmpty();
            }

            var page = await PostAsync<CommunicationHistoryDto>(owner, "history/search", new HistorySearchDto(target));
            page.Items.Should().ContainSingle().Which.Id.Should().Be(id);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));
        }

        async Task<DeliveryDetailsDto> WaitAsync(string status)
        {
            while (true)
            {
                var details = await owner.GetFromJsonAsync<DeliveryDetailsDto>($"{Root}/deliveries/{id}", Json, ct);
                if (details!.Item.Status == status)
                    return details;

                await Task.Delay(200, ct);
            }
        }
    }

    private static NgbPermissionKey[] OperatorPermissions(BusinessObjectRef target) =>
    [
        NgbSystemPermissions.CommunicationsView,
        new(NgbResourceKinds.Document, target.TypeCode, NgbPermissionActions.View),
        new(NgbResourceKinds.Document, target.TypeCode, NgbPermissionActions.ViewCommunications),
        new(NgbResourceKinds.Document, target.TypeCode, NgbPermissionActions.SendCommunication),
        new(NgbResourceKinds.Catalog, PropertyManagementCodes.Party, NgbPermissionActions.View),
        new(NgbResourceKinds.Report, PropertyManagementCodes.TenantStatement, NgbPermissionActions.Execute),
        new(NgbResourceKinds.Report, PropertyManagementCodes.TenantStatement, NgbPermissionActions.View)
    ];

    private PmApiFactory CreateMinioFactory(MinioIntegrationFixture storage, string endpoint)
        => new(fixture, new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Smtp:Host"] = "smtp.invalid",
            ["Communications:Smtp:Anonymous"] = "true",
            ["Communications:Email:FromAddress"] = "sender@example.org",
            ["Attachments:MinIO:InternalEndpoint"] = endpoint,
            ["Attachments:MinIO:PublicEndpoint"] = endpoint,
            ["Attachments:MinIO:AccessKey"] = storage.AccessKey,
            ["Attachments:MinIO:SecretKey"] = storage.SecretKey,
            ["Attachments:MinIO:Bucket"] = storage.Bucket,
            ["Attachments:MinIO:AllowInsecureHttp"] = "true"
        });
}
