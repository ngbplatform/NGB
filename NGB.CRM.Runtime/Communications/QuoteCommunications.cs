using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Definitions.Communications;
using NGB.Persistence.Catalogs;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;

namespace NGB.CRM.Runtime.Communications;

public static class QuoteCommunications
{
    internal const string Proposal = "crm.commercial_proposal";

    public static IServiceCollection AddQuoteCommunications(this IServiceCollection services)
    {
        services.AddSingleton(new CommunicationDefinition(Proposal, "Commercial Proposal", BusinessObjectKind.Document,
            CrmCodes.Quote, NotificationDeliveryChannel.Email, typeof(QuoteCommunications), "Quote.email.json",
            AllowCustomRecipient: true, PrintDocument: true));
        services.AddScoped<ICommunicationScenario, QuoteScenario>();
        services.AddScoped<ICommunicationWorkbook, QuoteWorkbook>();

        return services;
    }
}

internal sealed class QuoteScenario(
    IDocumentService service,
    ICatalogService catalogs,
    ICatalogRepository registry,
    INgbAccessChecker access)
    : ICommunicationScenario
{
    public string Code => QuoteCommunications.Proposal;

    public async Task<ScenarioData> ResolveAsync(PrepareCommunicationDto request, bool lockForSend, CancellationToken ct)
    {
        var document = await service.GetByIdAsync(CrmCodes.Quote, request.Target.Id, ct);
        var fields = document.Payload.Fields;
        if (fields is null
            || !fields.TryGetValue("amount", out var amount)
            || amount.ValueKind != JsonValueKind.Number
            || !amount.TryGetDecimal(out var total)
            || !fields.TryGetValue("currency", out var currency)
            || currency.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(currency.GetString()))
        {
            return new ScenarioData(string.Empty, [], Active: false);
        }

        var recipients = new List<BusinessRecipient>();
        var contactId = fields.GetValueOrDefault("contact_id");
        if (contactId.ValueKind == JsonValueKind.Object)
            contactId = contactId.GetProperty("id");

        if (contactId.ValueKind == JsonValueKind.String && contactId.TryGetGuid(out var id)
            && await access.HasAsync(NgbResourceKinds.Catalog, CrmCodes.Contact, NgbPermissionActions.View, ct))
        {
            if (lockForSend)
                await registry.GetForUpdateAsync(id, ct);

            var contact = await catalogs.GetByIdAsync(CrmCodes.Contact, id, ct);
            if (!contact.IsDeleted && !contact.IsMarkedForDeletion
                && contact.Payload.Fields?.GetValueOrDefault("is_active").ValueKind == JsonValueKind.True)
            {
                var email = contact.Payload.Fields.GetValueOrDefault("email").ToString();
                recipients.Add(new BusinessRecipient(id, contact.Display, email));
            }
        }

        return new ScenarioData(
            document.Number ?? document.Display ?? "Quote",
            recipients,
            total.ToString("0.00", CultureInfo.InvariantCulture),
            currency.GetString());
    }
}

internal sealed class QuoteWorkbook(IDocumentWorkbookService documents) : ICommunicationWorkbook
{
    public string Code => QuoteCommunications.Proposal;

    public async Task<string> GenerateAsync(PrepareCommunicationDto request, Stream destination, CancellationToken ct)
    {
        await documents.WriteAsync(CrmCodes.Quote, request.Target.Id, destination, ct);
        return "Quote.xlsx";
    }
}
