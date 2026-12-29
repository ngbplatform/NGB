using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.Contracts;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Providers;
using NGB.Runtime.Communications;
using NGB.Runtime.DependencyInjection;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.DependencyInjection;

public static class CommunicationWorkerServiceCollectionExtensions
{
    private const int MaxJobRecipients = 100;
    private const string MaintenanceSection = CommunicationConfiguration.Section + ":Maintenance";
    private const string RetentionKey = CommunicationConfiguration.Section + ":RetentionDays";
    private const string NotificationsSection = CommunicationConfiguration.Section + ":JobNotifications";

    public static IServiceCollection AddNgbCommunicationWorker(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddNgbCommunications(configuration);
        if (services.Any(x => x.ServiceType == typeof(CommunicationMaintenance)))
            return services;

        services.AddTransient<CommunicationMaintenance>();
        if (!configuration.IsNgbCommunicationsEnabled())
        {
            services.AddSingleton(new CommunicationMaintenanceOptions { Enabled = false });
            return services;
        }

        var channels = new Dictionary<NotificationDeliveryChannel, DeliveryOptions>();
        foreach (var channel in Enum.GetValues<NotificationDeliveryChannel>().Where(x => x != NotificationDeliveryChannel.InApp))
        {
            var senderType = CommunicationDispatch.SenderType(channel);
            var senders = services.Count(x => x.ServiceType == senderType);
            var registered = services.Any(x => x.ImplementationInstance is CommunicationProvider provider && provider.Channel == channel);
            if (senders != (registered ? 1 : 0))
                throw new NgbConfigurationViolationException($"Expected one sender per registered {channel} provider.");

            var options = configuration
                .GetSection(CommunicationConfiguration.ChannelSection(channel))
                .Get<DeliveryOptions>()
                ?? new DeliveryOptions();

            if (!options.IsValid)
                throw new NgbConfigurationViolationException($"Invalid {channel} delivery limits.");

            channels.Add(channel, options);
        }

        services.AddSingleton(sp => new CommunicationWorkerSettings(
            channels,
            sp.GetRequiredService<CommunicationProviders>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService<CommunicationWorker>();
        services.AddSingleton<CommunicationHealth>();
        services.AddHostedService(sp => sp.GetRequiredService<CommunicationHealth>());
        services.AddHealthChecks().AddCheck<CommunicationHealth>("Communications Delivery");

        var maintenance = configuration.GetSection(MaintenanceSection).Get<CommunicationMaintenanceOptions>()
            ?? new();
        maintenance.RetentionDays = configuration.GetValue(RetentionKey, CommunicationMaintenanceOptions.DefaultRetentionDays);
        maintenance.Schedule();
        services.AddSingleton(maintenance);

        var jobs = configuration.GetSection(NotificationsSection);
        if (!jobs.GetValue<bool>("Enabled"))
            return services;

        var recipients = (jobs["Recipients"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (recipients.Length is < 1 or > MaxJobRecipients || recipients.Any(address => !CommunicationAddress.IsMailbox(address)))
            throw new NgbConfigurationViolationException($"Provide 1 to {MaxJobRecipients} valid job notification recipients.");

        var notifier = services.LastOrDefault(x => x.ServiceType == typeof(IPlatformJobNotifier));
        if (notifier is not null && notifier.ImplementationType != typeof(NullPlatformJobNotifier))
            return services;

        if (notifier is not null)
            services.Remove(notifier);

        services.AddSingleton(new JobNotificationSettings(
            recipients,
            jobs.GetValue<bool>("IncludeCancelled"),
            jobs.GetValue<bool>("IncludeSkippedOverlap")));
        services.AddSingleton<IPlatformJobNotifier, CommunicationJobNotifier>();

        return services;
    }
}
