using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NGB.Communications.Providers;
using NGB.Communications.Storage;

namespace NGB.Testing.Communications;

internal static class CommunicationHostAssertions
{
    public static Dictionary<string, string?> Configuration(bool enabled, string? connectionString = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["ConnectionStrings__DefaultConnection"] = connectionString
                ?? "Host=127.0.0.1;Port=1;Database=ngb_test;Username=test;Password=test;Timeout=1;Pooling=false",
            ["KeycloakSettings__Issuer"] = "https://identity.example.test/realms/ngb",
            ["KeycloakSettings__ClientIds__0"] = "ngb-tests",
            ["ExternalLinksSettings__HealthUiUrl"] = "https://health.example.test",
            ["ExternalLinksSettings__BackgroundJobsUiUrl"] = "https://jobs.example.test",
            ["Serilog__WriteTo__1__Args__serverUrl"] = "http://127.0.0.1:5341",
            ["FeatureManagement__Communications"] = enabled.ToString(),
            ["FeatureManagement__Attachments"] = bool.FalseString,
            ["Attachments__MinIO__InternalEndpoint"] = "https://storage.example.test",
            ["Attachments__MinIO__PublicEndpoint"] = "https://storage.example.test",
            ["Attachments__MinIO__AccessKey"] = Guid.NewGuid().ToString("N"),
            ["Attachments__MinIO__SecretKey"] = Guid.NewGuid().ToString("N"),
            ["Communications__Smtp__Host"] = "smtp.invalid",
            ["Communications__Smtp__Anonymous"] = bool.TrueString,
            ["Communications__Email__FromAddress"] = "sender@example.org",
            ["Communications__Bucket"] = "ngb-test-snapshots"
        };
        if (connectionString is not null)
        {
            values["ConnectionStrings__Hangfire"] = connectionString;
            values["BackgroundJobs__Enabled"] = bool.FalseString;
        }

        return values;
    }

    public static async Task VerifyAsync<TProgram>(bool enabled, bool jobs) where TProgram : class
    {
        await using var factory = new WebApplicationFactory<TProgram>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetServices<CommunicationProvider>().Should().HaveCount(enabled ? 1 : 0);
        (services.GetService<ICommunicationSnapshotStorage>() is not null).Should().Be(enabled);
        (services.GetService<IEmailSender>() is not null).Should().Be(jobs && enabled);

        if (!jobs)
        {
            using var response = await client.PostAsync("/api/communications/history/search", null);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var health = services.GetRequiredService<HealthCheckService>();
        var result = await health.CheckHealthAsync(check => check.Name == "Communications Delivery", timeout.Token);
        result.Entries.Should().HaveCount(enabled ? 1 : 0);
        result.Status.Should().Be(HealthStatus.Healthy);
    }
}
