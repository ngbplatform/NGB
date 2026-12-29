using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.Communications.Providers;
using NGB.PostgreSql.DependencyInjection;
using NGB.Testing.Communications;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public static class CommunicationWorkerHost
{
    public static IHost Create(
        string connectionString,
        CommunicationProvider provider,
        CommunicationSmtpFixture smtp,
        Action<IServiceCollection>? configure = null,
        int rateLimitPerMinute = 0)
    {
        var configuration = new ConfigurationManager
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Email:PollIntervalSeconds"] = "1",
            ["Communications:Email:RateLimitPerMinute"] = rateLimitPerMinute.ToString()
        };

        return new HostBuilder().ConfigureServices(services =>
        {
            services.AddNgbPostgres(connectionString);
            services.AddSingleton(provider);
            services.AddScoped<IEmailSender>(_ => smtp.CreateSender());
            configure?.Invoke(services);
            services.AddNgbCommunicationWorker(configuration);
        }).Build();
    }
}
