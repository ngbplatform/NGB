using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using EquipmentInspection.Definitions;
using EquipmentInspection.Runtime;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Contracts.Metadata;
using Xunit;
using static EquipmentInspection.IntegrationTests.InspectionRequests;

namespace EquipmentInspection.IntegrationTests;

public sealed class InspectionCommunicationTests
{
    private static Dictionary<string, string> Settings(TestAttachmentStorage storage) => new(storage.Configuration)
    {
        ["FeatureManagement:Communications"] = "true",
        ["Communications:Smtp:Host"] = "smtp.invalid",
        ["Communications:Smtp:Anonymous"] = "true",
        ["Communications:Email:FromAddress"] = "inspections@example.test"
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Worker_reads_private_snapshots_created_by_the_api(bool configureBucketOnWorker)
    {
        await using var storage = new TestAttachmentStorage();
        await storage.StartAsync();
        var settings = Settings(storage);
        if (!configureBucketOnWorker)
            settings["Communications:Bucket"] = "ngb-communications";

        await using var host = new InspectionHost(configuration: settings);
        await host.StartAsync();
        await using var worker = new WebApplicationFactory<BackgroundJobs.Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", host.ConnectionString);
            builder.UseSetting("ConnectionStrings:Hangfire", host.ConnectionString);
            builder.UseSetting("KeycloakSettings:Issuer", host.IdentityIssuer);
            builder.UseSetting("KeycloakSettings:RequireHttpsMetadata", "false");
            builder.UseSetting("KeycloakSettings:ClientIds:0", TestIdentity.ClientId);
            foreach (var (key, value) in Settings(storage))
                builder.UseSetting(key, value);

            if (configureBucketOnWorker)
                builder.UseSetting("Communications:Bucket", "ngb-communications");
        });

        var apiStorage = host.Services.GetRequiredService<ICommunicationSnapshotStorage>();
        var workerStorage = worker.Services.GetRequiredService<ICommunicationSnapshotStorage>();
        var key = "snapshots/" + Guid.NewGuid().ToString("N");
        await using var source = new MemoryStream("inspection"u8.ToArray());
        await apiStorage.WriteAsync(key, source, source.Length, CancellationToken.None);
        await using var stored = await workerStorage.OpenReadAsync(key, source.Length, CancellationToken.None);
        using var destination = new MemoryStream();
        await stored.CopyToAsync(destination);
        Assert.Equal(source.ToArray(), destination.ToArray());
        await workerStorage.DeleteAsync(key, CancellationToken.None);
    }

    [Fact]
    public async Task Posted_inspection_queues_a_reviewed_workbook_once_for_a_custom_recipient()
    {
        await using var storage = new TestAttachmentStorage();
        await storage.StartAsync();
        var settings = Settings(storage);
        await using var host = new InspectionHost(configuration: settings);
        await host.StartAsync();
        using var admin = await host.CreateClientAsync("administrator");
        var (path, version) = await CreateCompleteInspectionAsync(admin);
        using var response = await ExecutePostAsync(admin, path, version, "report-inspection");
        var posted = await ReadActionAsync(response);
        Assert.Equal(DocumentStatus.Posted, posted.Document.Status);

        const string root = "/api/communications";
        var target = new BusinessObjectRef(BusinessObjectKind.Document, EquipmentDefinitions.InspectionCode, posted.Document.Id);
        var scenario = new PrepareCommunicationDto(target, InspectionCommunications.Code);
        var prepared = await PostAsync<PreparedCommunicationDto>(admin, root + "/prepare", scenario);
        Assert.Empty(prepared.Recipients);
        var manual = Assert.IsType<CommunicationDraftDto>(prepared.Manual);
        Assert.Contains(posted.Document.Number!, manual.Subject);
        var file = await PostAsync<CommunicationFileDto>(admin, root + "/attachments/generate", scenario);
        var bytes = await admin.GetByteArrayAsync($"{root}/attachments/{file.Id}/download");
        using var workbook = new ZipArchive(new MemoryStream(bytes));
        Assert.NotNull(workbook.GetEntry("xl/worksheets/sheet1.xml"));

        var recipient = new RecipientEditDto(null, "Reviewer", "reviewer@example.test", manual.Subject, manual.Message);
        var request = new PreviewCommunicationDto(scenario, prepared.Version, [recipient], [], file.Id);
        var preview = await PostAsync<CommunicationPreviewDto>(admin, root + "/preview", request);
        Assert.Equal(recipient.Address, Assert.Single(preview.Recipients).Address);
        var confirmation = new ConfirmCommunicationDto(request, preview.Confirmation, Guid.NewGuid());
        using var queued = await admin.PostAsJsonAsync(root + "/send", confirmation, Json);
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        var receipt = await queued.Content.ReadFromJsonAsync<CommunicationQueuedDto>(Json);
        var original = Assert.Single(receipt!.DeliveryIds);
        var replay = await PostAsync<CommunicationQueuedDto>(admin, root + "/send", confirmation);
        Assert.Equal(original, Assert.Single(replay.DeliveryIds));
        var history = await PostAsync<CommunicationHistoryDto>(admin, root + "/history/search", new HistorySearchDto(target));
        Assert.Equal(original, Assert.Single(history.Items).Id);
    }
}
