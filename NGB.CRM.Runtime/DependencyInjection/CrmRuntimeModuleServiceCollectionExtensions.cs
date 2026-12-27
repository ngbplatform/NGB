using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NGB.Application.Abstractions.Services;
using NGB.CRM.DependencyInjection;
using NGB.CRM.Runtime.DocumentActions;
using NGB.CRM.Contracts.Dashboard;
using NGB.CRM.Runtime.Dashboard;
using NGB.CRM.Runtime.Documents.Validation;
using NGB.CRM.Runtime.Posting;
using NGB.CRM.Runtime.Reporting;
using NGB.CRM.Runtime.Reporting.Datasets;
using NGB.CRM.Runtime.WorkCenter;
using NGB.CRM.Security;
using NGB.CRM.WorkCenter;
using NGB.Definitions.WorkCenter;
using NGB.Definitions;
using NGB.Definitions.Documents.Posting;
using NGB.Definitions.Documents.Validation;
using NGB.Runtime.Documents.Derivations;
using NGB.Runtime.Security;
using NGB.Tools.Diagnostics;

namespace NGB.CRM.Runtime.DependencyInjection;

public static class CrmRuntimeModuleServiceCollectionExtensions
{
    public static IServiceCollection AddCrmRuntimeModule(this IServiceCollection services)
    {
        services.Configure<NgbAdministratorOptions>(options => options.ApplicationRoleCodes.Add("crm.administrator"));
        services.TryAddSingleton(new CrmDemoSeedOptions());
        services.TryAddSingleton(new CrmDemoAdministratorOptions());
        services.TryAddScoped<ICrmSetupService, CrmSetupService>();
        services.TryAddScoped<ICrmDemoSeedService, CrmDemoSeedService>();
        services.TryAddScoped<ICrmDashboardService, CrmDashboardService>();

        services.AddDefinitionBoundScoped<IDocumentPostValidator, LeadIntakePostValidator>();
        services.AddDefinitionBoundScoped<IDocumentPostValidator, LeadQualificationPostValidator>();
        services.AddDefinitionBoundScoped<IDocumentPostValidator, LeadConversionPostValidator>();
        services.AddDefinitionBoundScoped<IDocumentPostValidator, OpportunityUpdatePostValidator>();
        services.AddDefinitionBoundScoped<IDocumentPostValidator, QuotePostValidator>();
        services.AddDefinitionBoundScoped<IDocumentPostValidator, ActivityLogPostValidator>();

        services.AddDefinitionBoundScoped<IDocumentReferenceRegisterPostingHandler, LeadIntakeReferenceRegisterPostingHandler>();
        services.AddDefinitionBoundScoped<IDocumentReferenceRegisterPostingHandler, LeadQualificationReferenceRegisterPostingHandler>();
        services.AddDefinitionBoundScoped<IDocumentReferenceRegisterPostingHandler, LeadConversionReferenceRegisterPostingHandler>();
        services.AddDefinitionBoundScoped<IDocumentReferenceRegisterPostingHandler, OpportunityUpdateReferenceRegisterPostingHandler>();
        services.AddDefinitionBoundScoped<IDocumentReferenceRegisterPostingHandler, QuoteReferenceRegisterPostingHandler>();
        services.AddDefinitionBoundScoped<IDocumentReferenceRegisterPostingHandler, ActivityLogReferenceRegisterPostingHandler>();

        services.TryAddScoped<CrmLeadQualificationDerivationHandler>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentDerivationHandler, CrmLeadQualificationDerivationHandler>());
        services.TryAddScoped<CrmLeadConversionDerivationHandler>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentDerivationHandler, CrmLeadConversionDerivationHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDefinitionsContributor, CrmDocumentDerivationDefinitionsContributor>());
        services.TryAddKeyedSingleton("crm.lead", (_, _) => new NgbDiagnostics(
            ["crm.qualification.request", "crm.qualification.cancel", "crm.qualification.complete"],
            ["read", "schedule"],
            new Dictionary<string, string>
            {
                ["crm.qualification.activated"] = "{task}",
                ["crm.qualification.duplicate"] = "{task}",
                ["crm.qualification.cancelled"] = "{task}"
            }));
        services.TryAddScoped<CrmWorkCenterPolicy>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IDocumentActionCompletedWorkCenterPolicy, CrmWorkCenterPolicy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkCenterPreferenceDefinitionSource, CrmWorkCenterPreferenceDefinitionSource>());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDefinitionsContributor, CrmPostingDefinitionsContributor>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportDefinitionSource, CrmCanonicalReportDefinitionSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportDatasetSource, CrmOperationalReportsDatasetSource>());

        return services;
    }
}
