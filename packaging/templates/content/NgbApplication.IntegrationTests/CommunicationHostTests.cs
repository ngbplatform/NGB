extern alias Worker;

using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Storage;
using NGB.PostgreSql.Bootstrap;
using Testcontainers.PostgreSql;
using Xunit;

namespace NgbApplication.IntegrationTests;

public sealed class CommunicationHostTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("starter-snapshots")]
    public async Task Communications_register_private_storage_in_both_hosts_and_protect_history(string? bucket)
    {
        await using var postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await postgres.StartAsync();
        await DatabaseBootstrapper.InitializeAsync(postgres.GetConnectionString(), default);
        await using var identity = new TestIdentity();
        await identity.StartAsync();

        void Configure(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", postgres.GetConnectionString());
            builder.UseSetting("KeycloakSettings:Issuer", identity.Issuer);
            builder.UseSetting("KeycloakSettings:RequireHttpsMetadata", "false");
            builder.UseSetting("KeycloakSettings:ClientIds:0", TestIdentity.ClientId);
            builder.UseSetting("FeatureManagement:Attachments", "false");
            builder.UseSetting("FeatureManagement:Communications", "true");
            builder.UseSetting("Attachments:MinIO:InternalEndpoint", "https://storage.invalid");
            builder.UseSetting("Attachments:MinIO:AccessKey", Guid.NewGuid().ToString("N"));
            builder.UseSetting("Attachments:MinIO:SecretKey", Guid.NewGuid().ToString("N"));
            builder.UseSetting("Communications:Smtp:Host", "smtp.invalid");
            builder.UseSetting("Communications:Smtp:Anonymous", "true");
            builder.UseSetting("Communications:Email:FromAddress", "starter@example.test");
            if (bucket is not null)
                builder.UseSetting("Communications:Bucket", bucket);
        }

        await using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(Configure);
        await using var worker = new WebApplicationFactory<Worker::Program>().WithWebHostBuilder(Configure);
        using var client = api.CreateClient();
        using var history = await client.PostAsync("/api/communications/history/search", null);
        Assert.Equal(HttpStatusCode.Unauthorized, history.StatusCode);
        Assert.NotNull(api.Services.GetService<ICommunicationSnapshotStorage>());
        Assert.NotNull(worker.Services.GetService<ICommunicationSnapshotStorage>());
    }
}
