using EquipmentInspection.Definitions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Definitions;
using NGB.Definitions.Communications;
using NGB.Runtime.Communications;

namespace EquipmentInspection.Runtime;

public sealed class InspectionCommunications : IDefinitionsContributor
{
    public const string Code = "example.inspection-report";

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<IDefinitionsContributor, InspectionCommunications>();
        services.AddSingleton(new CommunicationDefinition(Code, "Send Inspection Report", BusinessObjectKind.Document,
            EquipmentDefinitions.InspectionCode, NotificationDeliveryChannel.Email, typeof(InspectionCommunications),
            "Inspection.email.json", AllowCustomRecipient: true, PrintDocument: true));
        services.AddScoped<ICommunicationScenario, InspectionScenario>();
        services.AddScoped<ICommunicationWorkbook, InspectionWorkbook>();
    }

    public void Contribute(DefinitionsBuilder builder)
    {
        builder.AddOutputTemplate<InspectionCommunications>(OutputTemplateKind.DocumentPrint,
            EquipmentDefinitions.InspectionCode, "Inspection.Output.Document.xlsx");
    }
}

internal sealed class InspectionScenario(IDocumentService documents) : ICommunicationScenario
{
    public string Code => InspectionCommunications.Code;

    public async Task<ScenarioData> ResolveAsync(PrepareCommunicationDto request, bool lockForSend, CancellationToken ct)
    {
        var document = await documents.GetByIdAsync(EquipmentDefinitions.InspectionCode, request.Target.Id, ct);
        // InspectionNumberingPolicy assigns a number when the draft is created.
        return new ScenarioData(document.Number!, []);
    }
}

internal sealed class InspectionWorkbook(IDocumentWorkbookService workbooks) : ICommunicationWorkbook
{
    public string Code => InspectionCommunications.Code;

    public async Task<string> GenerateAsync(PrepareCommunicationDto request, Stream destination, CancellationToken ct)
    {
        await workbooks.WriteAsync(EquipmentDefinitions.InspectionCode, request.Target.Id, destination, ct);
        return "Inspection.xlsx";
    }
}
