using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Common;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.PropertyManagement.Api.IntegrationTests.Support;
using NGB.PropertyManagement.Runtime;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public static class CommunicationLeaseSeed
{
    public static async Task<Guid> SeedLeaseAsync(PmApiFactory factory, string number = "101")
    {
        await using var scope = factory.Services.CreateAsyncScope();

        var setup = scope.ServiceProvider.GetRequiredService<IPropertyManagementSetupService>();
        var catalogs = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        var documents = scope.ServiceProvider.GetRequiredService<IDocumentService>();

        await setup.EnsureDefaultsAsync(CancellationToken.None);

        var party = await catalogs.CreateAsync(PropertyManagementCodes.Party, Payload(new
        {
            display = number == "101" ? "Tenant" : $"Tenant {number}",
            email = number == "101" ? "tenant@example.org" : $"tenant{number}@example.org",
            is_tenant = true
        }), CancellationToken.None);
        var building = await catalogs.CreateAsync(PropertyManagementCodes.Property, Payload(new
        {
            kind = "Building",
            address_line1 = number == "101" ? "1 Hudson St" : $"{number} Hudson St",
            city = "Hoboken",
            state = "NJ",
            zip = "07030"
        }), CancellationToken.None);

        var unit = await catalogs.CreateAsync(PropertyManagementCodes.Property, Payload(new
        {
            kind = "Unit",
            parent_property_id = building.Id,
            unit_no = number
        }), CancellationToken.None);

        var lease = await documents.CreateDraftAsync(PropertyManagementCodes.Lease, Payload(new
        {
            property_id = unit.Id,
            start_on_utc = "2026-02-01",
            rent_amount = "1000.00"
        }, LeaseParts.PrimaryTenant(party.Id)), CancellationToken.None);
        await documents.PostAsync(PropertyManagementCodes.Lease, lease.Id, CancellationToken.None);

        await PostChargeAsync(factory, lease.Id);
        return lease.Id;
    }

    public static async Task PostChargeAsync(PmApiFactory factory, Guid leaseId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var catalogs = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        var documents = scope.ServiceProvider.GetRequiredService<IDocumentService>();
        var chargeTypes = await catalogs.GetPageAsync(PropertyManagementCodes.ReceivableChargeType,
            new PageRequestDto(0, 50, null), CancellationToken.None);
        var utilityType = chargeTypes.Items.Single(x => string.Equals(x.Display, "Utility", StringComparison.OrdinalIgnoreCase));

        var charge = await documents.CreateDraftAsync(PropertyManagementCodes.ReceivableCharge, Payload(new
        {
            lease_id = leaseId,
            charge_type_id = utilityType.Id,
            due_on_utc = "2026-04-05",
            amount = "100.00",
            memo = "PRIVATE-MEMO-1842"
        }), CancellationToken.None);
        await documents.PostAsync(PropertyManagementCodes.ReceivableCharge, charge.Id, CancellationToken.None);
    }

    public static RecordPayload Payload(object fields, IReadOnlyDictionary<string, RecordPartPayload>? parts = null)
    {
        var element = JsonSerializer.SerializeToElement(fields);
        var dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
            dict[property.Name] = property.Value;

        return new RecordPayload(dict, parts);
    }
}
