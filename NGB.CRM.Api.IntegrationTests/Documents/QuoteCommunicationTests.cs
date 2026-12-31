using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NGB.Application.Abstractions.Services;
using NGB.Attachments.MinIO;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.CRM.Api.IntegrationTests.Infrastructure;
using NGB.CRM.Runtime.Communications;
using NGB.IntegrationTests.Content;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using NGB.Runtime.CurrentActor;
using NGB.Runtime.DependencyInjection;
using NGB.Runtime.Security;
using NGB.Runtime.UnitOfWork;
using NGB.Testing.Communications;
using NGB.Testing.Minio;
using Xunit;

namespace NGB.CRM.Api.IntegrationTests.Documents;

[Collection(CrmDocumentsPostgresCollection.Name)]
public sealed class QuoteCommunicationTests(CrmPostgresFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Quote_requires_print_and_custom_recipient_rights_and_delivers_two_independent_copies()
    {
        using var seed = CrmHostFactory.Create(fixture.ConnectionString, ContentIntegrationAssertions.Configure);
        await using var setup = seed.Services.CreateAsyncScope();
        var quote = await CrmDocuments_Lifecycle_And_Validation_P0Tests.CreatePostedQuoteAsync(setup.ServiceProvider);
        var documents = setup.ServiceProvider.GetRequiredService<IDocumentService>();
        var before = await documents.GetByIdAsync(CrmCodes.Quote, quote.Quote, default);
        await using var storage = new MinioIntegrationFixture(communications: true);
        await storage.InitializeAsync();
        await using var smtp = new CommunicationSmtpFixture();
        using var host = CrmHostFactory.Create(fixture.ConnectionString, services =>
        {
            services.AddSingleton(new CommunicationProvider(NotificationDeliveryChannel.Email, "smtp",
                "owner@example.test", AllowsAttachments: true));
            ContentIntegrationAssertions.Configure(services, communications: true);
            services.AddScoped<INgbAccessChecker, NgbAccessChecker>();
            services.AddNgbBusinessCommunications(new DeliveryOptions());
            services.AddQuoteCommunications();
            services.AddNgbMinioCommunications(options =>
            {
                options.InternalEndpoint = storage.Endpoint;
                options.AccessKey = storage.AccessKey;
                options.SecretKey = storage.SecretKey;
                options.Bucket = storage.Bucket;
                options.AllowInsecureHttp = true;
            }, "ngb-communications");
            services.AddScoped<IEmailSender>(_ => smtp.CreateSender());
        });

        var target = new BusinessObjectRef(BusinessObjectKind.Document, CrmCodes.Quote, quote.Quote);
        var request = new PrepareCommunicationDto(target, "crm.commercial_proposal");
        var subject = setup.ServiceProvider.GetRequiredService<ICurrentActorContext>().Current!.AuthSubject;
        var role = new CommunicationTestRole(setup.ServiceProvider, subject);
        var permissions = new NgbPermissionKey[]
        {
            NgbSystemPermissions.CommunicationsView,
            new(NgbResourceKinds.Document, CrmCodes.Quote, NgbPermissionActions.View),
            new(NgbResourceKinds.Document, CrmCodes.Quote, NgbPermissionActions.ViewCommunications),
            new(NgbResourceKinds.Document, CrmCodes.Quote, NgbPermissionActions.SendCommunication),
            new(NgbResourceKinds.Catalog, CrmCodes.Contact, NgbPermissionActions.View)
        };
        var manual = new RecipientEditDto(null, "Reviewer", "review@example.test", "Proposal", "Independent copy");
        await role.GrantAsync(permissions);
        await using (var limited = host.Services.CreateAsyncScope())
        {
            var service = limited.ServiceProvider.GetRequiredService<ICommunicationService>();
            var denied = await service.PrepareAsync(request, default);
            denied.Manual.Should().BeNull();
            var forge = () => service.PreviewAsync(new PreviewCommunicationDto(request, denied.Version, [manual], []), default);
            await forge.Should().ThrowAsync<NgbPermissionDeniedException>();
            var files = limited.ServiceProvider.GetRequiredService<ICommunicationFiles>();
            var generate = () => files.GenerateAsync(request, default);
            await generate.Should().ThrowAsync<NgbPermissionDeniedException>();
        }

        await role.GrantAsync([.. permissions,
            new(NgbResourceKinds.Document, CrmCodes.Quote, NgbPermissionActions.Print),
            new(NgbResourceKinds.Document, CrmCodes.Quote, NgbPermissionActions.SendCommunicationToCustomRecipient)]);
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var communications = services.GetRequiredService<ICommunicationService>();
        var prepared = await communications.PrepareAsync(request, default);
        var contact = prepared.Recipients.Should().ContainSingle().Which;
        contact.Address.Should().Be("lina.stone@lifecycle.example");
        prepared.Manual.Should().NotBeNull();
        var snapshots = services.GetRequiredService<ICommunicationFiles>();
        var generated = await snapshots.GenerateAsync(request, default);
        var download = await snapshots.DownloadAsync(generated.Id, default);
        await using var content = download.Content;
        using var stream = new MemoryStream();
        await content.CopyToAsync(stream);
        var bytes = stream.ToArray();
        await VerifyWorkbookAsync(bytes);

        var edit = new RecipientEditDto(contact.RecipientId, null, null, contact.Subject, contact.Message);
        var draft = new PreviewCommunicationDto(request, prepared.Version, [edit, manual], [], generated.Id);
        using var reads = new CommunicationReadCounter();
        var preview = await communications.PreviewAsync(draft, default);
        reads.Documents.Should().Be(1);
        var command = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());
        var receipt = await communications.SendAsync(command, default);
        reads.Documents.Should().Be(3);
        (await communications.SendAsync(command, default)).Should().BeEquivalentTo(receipt);
        receipt.DeliveryIds.Should().HaveCount(2).And.OnlyHaveUniqueItems();

        await DeliverAsync(services, receipt, smtp, bytes);
        var history = services.GetRequiredService<ICommunicationHistory>();
        var page = await history.SearchAsync(new HistorySearchDto(target), default);
        reads.Documents.Should().Be(3);
        page.Items.Should().HaveCount(2).And.OnlyContain(x => x.Status == "Accepted" && x.Attempts == 1);
        page.Options!.RecordTypes.Should().ContainSingle().Which.Value.Should().Be(target.TypeCode);
        var after = await documents.GetByIdAsync(CrmCodes.Quote, quote.Quote, default);
        JsonSerializer.Serialize(after).Should().Be(JsonSerializer.Serialize(before));
    }

    private static async Task DeliverAsync(IServiceProvider services, CommunicationQueuedDto receipt,
        CommunicationSmtpFixture smtp, byte[] bytes)
    {
        const string consumer = "communications.email";
        var repo = services.GetRequiredService<IDeliveryRepository>();
        var provider = services.GetRequiredService<CommunicationProvider>();
        var uow = services.GetRequiredService<IUnitOfWork>();
        var dispatch = services.GetRequiredService<CommunicationDispatch>();
        var claims = await uow.ExecuteInUowTransactionAsync(ct =>
            repo.ClaimAsync(provider, consumer, 10, DateTime.UtcNow, ct));
        claims.Select(x => x.Id!.Value).Should().BeEquivalentTo(receipt.DeliveryIds);

        foreach (var claim in claims)
        {
            var result = await dispatch.SendAsync(claim, provider.Channel, new DeliveryOptions(),
                token => uow.ExecuteInUowTransactionAsync(ct =>
                    repo.BeginTransmissionAsync(claim, consumer, DateTime.UtcNow, ct), token), default);
            result.Status.Should().Be(DeliveryStatus.Accepted, "SMTP returned {0}", result.ReasonCode);
            (await uow.ExecuteInUowTransactionAsync(ct =>
                repo.FinishAsync(claim, consumer, result, DateTime.UtcNow, ct))).Should().BeTrue();
        }

        smtp.Connections.Should().Be(1);
        smtp.Messages.Select(x => x.Envelope).Should().BeEquivalentTo("lina.stone@lifecycle.example", "review@example.test");
        smtp.Messages.Select(x => x.Message.MessageId).Should().OnlyHaveUniqueItems();
        foreach (var (address, message) in smtp.Messages)
        {
            message.To.Mailboxes.Should().ContainSingle().Which.Address.Should().Be(address);
            message.Cc.Count.Should().Be(0);
            message.Bcc.Count.Should().Be(0);
            foreach (var body in new[] { message.TextBody, message.HtmlBody })
            {
                body.Should().NotBeNullOrEmpty().And.NotContain("Lifecycle enablement");
                if (address == "review@example.test")
                    body.Should().Contain("Independent copy").And.NotContain("6500.00");
                else
                    body.Should().Contain("6500.00").And.NotContain("Independent copy");
            }

            var file = message.Attachments.OfType<MimePart>().Should().ContainSingle().Which;
            file.FileName.Should().Be("Quote.xlsx");
            using var decoded = new MemoryStream();
            await file.Content!.DecodeToAsync(decoded);
            decoded.ToArray().Should().Equal(bytes);
        }
    }

    private static async Task VerifyWorkbookAsync(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries.Where(x => x.Name.EndsWith(".xml", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(entry.Open());
            (await reader.ReadToEndAsync()).Should().NotContain("Lifecycle enablement");
        }

        await using var sheet = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml = await XDocument.LoadAsync(sheet, LoadOptions.None, default);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var total = xml.Descendants(ns + "c").Single(x => x.Attribute("r")?.Value == "F10");
        total.Element(ns + "v")!.Value.Should().MatchRegex("^6500([.]0+)?$");
    }
}
