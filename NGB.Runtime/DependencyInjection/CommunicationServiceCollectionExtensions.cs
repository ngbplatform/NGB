using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Configuration;
using NGB.Communications.Providers;
using NGB.Runtime.Admin;
using NGB.Runtime.Communications;
using NGB.Runtime.WorkCenter;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.DependencyInjection;

public static class CommunicationServiceCollectionExtensions
{
    public static bool IsNgbCommunicationsEnabled(this IConfiguration configuration)
        => bool.TryParse(configuration[CommunicationConfiguration.FeatureKey], out var enabled) && enabled;

    public static IServiceCollection AddNgbCommunications(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddNgbFeatureManagement(configuration);

        if (!configuration.IsNgbCommunicationsEnabled())
            return services;

        var providers = services
            .Where(x => x.ServiceType == typeof(CommunicationProvider))
            .Select(x => x.ImplementationInstance as CommunicationProvider
                ?? throw new NgbConfigurationViolationException("Communication providers must use singleton descriptors."))
            .ToArray();

        CommunicationProviders.Index(providers);

        services.TryAddSingleton<CommunicationProviders>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new DeliveryPolicy(sp.GetRequiredService<TimeProvider>(), Random.Shared));
        services.TryAddScoped<WorkCenterDeliveryChannels>();
        services.TryAddScoped<TaskCreationNotification>();
        services.TryAddScoped<ExternalNotificationService>();
        services.TryAddScoped<CommunicationQueue>();
        services.TryAddScoped<ICommunicationQueue, NotificationQueue>();
        services.TryAddScoped<CommunicationDispatch>();

        return services;
    }

    public static IServiceCollection AddNgbBusinessCommunications(this IServiceCollection services, DeliveryOptions limits)
        => services.AddNgbBusinessCommunications(limits, isolateStorageOperations: false);

    public static IServiceCollection AddNgbBusinessCommunications(this IServiceCollection services,
        DeliveryOptions limits,
        bool isolateStorageOperations)
    {
        if (!limits.IsValid)
            throw new NgbConfigurationViolationException("Invalid attachment count or size.");

        services.TryAddSingleton(limits);
        services.TryAddSingleton<CommunicationTemplates>();
        services.TryAddSingleton<CommunicationHistoryOptions>();
        services.TryAddScoped<CommunicationAccess>();
        services.TryAddScoped<CommunicationFiles>();
        services.TryAddScoped<CommunicationPreparation>();
        services.TryAddScoped<CommunicationHistory>();
        services.TryAddScoped<CommunicationService>();
        services.TryAddScoped<CommunicationStorage>();
        services.TryAddScoped<CommunicationOperations>();
        services.TryAddScoped(sp => new CommunicationPhase<CommunicationService>(sp, isolateStorageOperations));
        services.TryAddScoped(sp => new CommunicationPhase<CommunicationFiles>(sp, isolateStorageOperations));
        services.TryAddScoped<ICommunicationHistory>(sp => sp.GetRequiredService<CommunicationHistory>());
        services.TryAddScoped<ICommunicationFiles>(sp => sp.GetRequiredService<CommunicationOperations>());
        services.TryAddScoped<ICommunicationService>(sp => sp.GetRequiredService<CommunicationOperations>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMainMenuContributor, CommunicationMenuContributor>());

        return services;
    }

    public static void ValidateCommunicationDefinitions(this IServiceProvider services)
    {
        if (services.GetService<WorkCenterDeliveryChannels>() is { } channels)
            channels.Validate(services.GetService<WorkCenterPreferenceDefinitionRegistry>());

        var templates = services.GetRequiredService<CommunicationTemplates>();
        var scenarios = services.GetServices<ICommunicationScenario>().ToArray();
        var generators = services.GetServices<ICommunicationWorkbook>().ToArray();

        foreach (var definition in templates.Definitions)
        {
            if (scenarios.Count(x => x.Code == definition.Code) != 1
                || generators.Count(x => x.Code == definition.Code) > 1)
            {
                throw new NgbConfigurationViolationException($"Invalid communication scenario '{definition.Code}'.");
            }
        }

        foreach (var scenario in scenarios)
        {
            templates.Get(scenario.Code);
        }
    }
}
