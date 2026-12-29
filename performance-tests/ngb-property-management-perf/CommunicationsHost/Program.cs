using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Providers;
using NGB.Performance.Communications;
using NGB.PropertyManagement.Api.IntegrationTests.Communications;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Testing.Minio;

if (args.Length != 3 || args[0] is not ("load" or "stress" or "soak" or "delivery" or "upgrade"))
    throw new ArgumentException("Use the pm:communications scripts from performance-tests.");

var profile = args[0];
var directory = Path.GetFullPath(args[1]);
var workspace = Path.GetFullPath(args[2]);
using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(profile == "soak" ? 85 : 35));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    lifetime.Cancel();
};
var ct = lifetime.Token;
var metrics = new DatabaseMetrics();
if (profile == "upgrade")
{
    await MigrationRun.ExecuteAsync(directory, metrics, ct);
    return;
}

var fixture = new MixedFixture(metrics);
try
{
    await fixture.InitializeAsync();
    await fixture.ResetDatabaseAsync(ct);
    await using var storage = new MinioIntegrationFixture(communications: true);
    await storage.InitializeAsync();
    await using var factory = new PmApiFactory(fixture, new Dictionary<string, string?>
    {
        ["FeatureManagement:Attachments"] = "true",
        ["FeatureManagement:Communications"] = "true",
        ["Communications:Smtp:Host"] = "smtp.invalid",
        ["Communications:Smtp:Anonymous"] = "true",
        ["Communications:Email:FromAddress"] = "sender@example.org",
        ["Attachments:MinIO:InternalEndpoint"] = storage.Endpoint,
        ["Attachments:MinIO:PublicEndpoint"] = storage.Endpoint,
        ["Attachments:MinIO:AccessKey"] = storage.AccessKey,
        ["Attachments:MinIO:SecretKey"] = storage.SecretKey,
        ["Attachments:MinIO:Bucket"] = storage.Bucket,
        ["Attachments:MinIO:AllowInsecureHttp"] = "true"
    });
    factory.UseKestrel(0);
    using var client = factory.CreateClient();
    var lease = await CommunicationLeaseSeed.SeedLeaseAsync(factory);
    var provider = factory.Services.GetRequiredService<CommunicationProvider>();
    if (profile == "delivery")
    {
        await DeliveryMatrix.ExecuteAsync(directory, fixture, provider, storage, lease, ct);
    }
    else
    {
        var mixed = new MixedRun(directory, workspace, profile, fixture, factory, storage);
        await mixed.ExecuteAsync(provider, lease, ct);
    }

    await metrics.SaveAsync(directory, ct);
}
finally
{
    await fixture.DisposeAsync();
}
