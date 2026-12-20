using Microsoft.Extensions.DependencyInjection.Extensions;
using NGB.BackgroundJobs.Catalog;
using NGB.BackgroundJobs.Contracts;
using NGB.PropertyManagement.BackgroundJobs.Catalog;
using NGB.PropertyManagement.BackgroundJobs.Jobs;
using NGB.PropertyManagement.BackgroundJobs.Services;
using NGB.Tools.Diagnostics;

namespace NGB.PropertyManagement.BackgroundJobs.DependencyInjection;

public static class PropertyManagementBackgroundJobsServiceCollectionExtensions
{
    public static IServiceCollection AddPropertyManagementBackgroundJobsModule(this IServiceCollection services)
    {
        services.TryAddKeyedSingleton("pm.rent", (_, _) => new NgbDiagnostics(
            ["pm.rent.generate", "pm.rent.continue"],
            ["read", "plan", "deduplicate", "execute"],
            new Dictionary<string, string>
            {
                ["pm.rent.lease_reads"] = "{item}",
                ["pm.rent.candidates"] = "{item}",
                ["pm.rent.created"] = "{item}",
                ["pm.rent.skipped"] = "{item}",
                ["pm.rent.cleaned_up"] = "{item}",
                ["pm.rent.failed"] = "{item}"
            }));

        services.TryAddScoped<RentChargeCandidateWorker>();
        services.TryAddScoped<IRentChargeCandidateBatchExecutor, ScopedRentChargeCandidateBatchExecutor>();
        services.TryAddScoped<GenerateMonthlyRentChargesService>();
        services.TryAddTransient<GenerateMonthlyRentChargesJob>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IBackgroundJobCatalogContributor, PropertyManagementBackgroundJobCatalogContributor>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<IPlatformBackgroundJob, GenerateMonthlyRentChargesJob>());

        return services;
    }

    private sealed class PropertyManagementBackgroundJobCatalogContributor : IBackgroundJobCatalogContributor
    {
        public IReadOnlyCollection<string> GetJobIds() => PropertyManagementBackgroundJobCatalog.All;
    }
}
