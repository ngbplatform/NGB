using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NGB.Communications.Configuration;
using NGB.Runtime.DependencyInjection;

namespace NGB.Api.Communications;

public static class CommunicationApiExtensions
{
    public static IServiceCollection AddNgbCommunicationsApi(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddNgbCommunications(configuration);

        if (configuration.GetValue<bool>("FeatureManagement:Communications"))
        {
            var limits = configuration.GetSection("Communications:Email").Get<DeliveryOptions>()
                ?? new DeliveryOptions();

            services.AddNgbBusinessCommunications(limits, isolateStorageOperations: true);
            services.AddHostedService<CommunicationStartup>();
        }

        return services;
    }
}

internal sealed class CommunicationStartup(
    IServiceScopeFactory scopes,
    IEnumerable<CommunicationConfigurationIssue> issues,
    ILogger<CommunicationStartup> logger)
    : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        foreach (var issue in issues)
        {
            logger.LogWarning("Communication channel {Channel} unavailable ({Reason})", issue.Channel, issue.Reason);
        }

        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.ValidateCommunicationDefinitions();
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
