using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Contracts.Reporting;
using NGB.Core.Security;
using NGB.Definitions.Communications;
using NGB.Persistence.Catalogs;
using NGB.PropertyManagement.Reporting;
using NGB.PropertyManagement.Runtime.Documents.Validation;
using NGB.PropertyManagement.Runtime.Policy;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;

namespace NGB.PropertyManagement.Runtime.Communications;

public static class LeaseCommunications
{
    internal const string Statement = "pm.tenant_statement";
    internal const string Reminder = "pm.payment_reminder";

    public static IServiceCollection AddLeaseCommunications(this IServiceCollection services, string currency)
    {
        if (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            throw new NgbConfigurationViolationException("Configure a three-letter lease currency.");

        services.AddSingleton(new CommunicationDefinition(Statement, "Tenant Statement", BusinessObjectKind.Document,
            PropertyManagementCodes.Lease, NotificationDeliveryChannel.Email, typeof(LeaseCommunications),
            "TenantStatement.email.json", ReportCode: PropertyManagementCodes.TenantStatement, RequiresPeriod: true));
        services.AddSingleton(new CommunicationDefinition(Reminder, "Payment Reminder", BusinessObjectKind.Document,
            PropertyManagementCodes.Lease, NotificationDeliveryChannel.Email, typeof(LeaseCommunications), "PaymentReminder.email.json"));
        services.AddScoped<ICommunicationScenario>(sp => ActivatorUtilities.CreateInstance<LeaseScenario>(sp, Statement, currency));
        services.AddScoped<ICommunicationScenario>(sp => ActivatorUtilities.CreateInstance<LeaseScenario>(sp, Reminder, currency));
        services.AddScoped<ICommunicationWorkbook, TenantStatementWorkbook>();

        return services;
    }
}

internal sealed class LeaseScenario(
    string code,
    string currency,
    IDocumentService documents,
    ICatalogService catalogs,
    ICatalogRepository registry,
    IPropertyManagementPartyReader parties,
    ITenantStatementReader statements,
    INgbAccessChecker access,
    TimeProvider clock) : ICommunicationScenario
{
    public string Code => code;

    public async Task<ScenarioData> ResolveAsync(PrepareCommunicationDto request, bool lockForSend, CancellationToken ct)
    {
        await access.RequireAsync(NgbResourceKinds.Catalog, PropertyManagementCodes.Party, NgbPermissionActions.View, ct);
        await access.RequireAsync(NgbResourceKinds.Report, PropertyManagementCodes.TenantStatement, NgbPermissionActions.Execute, ct);
        var lease = await documents.GetByIdAsync(PropertyManagementCodes.Lease, request.Target.Id, ct);
        var primary = lease.Payload.Parts?.GetValueOrDefault("parties")?.Rows
            .Where(x => x.GetValueOrDefault("is_primary").ValueKind == JsonValueKind.True).ToArray();
        if (primary is not { Length: 1 } || primary[0].GetValueOrDefault("role").ToString() != "PrimaryTenant"
            || !primary[0].TryGetValue("party_id", out var party))
            throw new NgbArgumentInvalidException("lease", "Exactly one primary tenant is required.");

        if (party.ValueKind == JsonValueKind.Object)
            party = party.GetProperty("id");

        var id = party.GetGuid();
        if (lockForSend)
            await registry.GetForUpdateAsync(id, ct);

        await PartyRoleValidationGuards.EnsureTenantPartyAsync(PropertyManagementCodes.Lease, "party_id", id, parties, ct);
        var tenant = await catalogs.GetByIdAsync(PropertyManagementCodes.Party, id, ct);
        var email = tenant.Payload.Fields?.GetValueOrDefault("email").ToString();
        var recipient = new BusinessRecipient(id, tenant.Display, email);
        var display = lease.Number ?? lease.Display ?? "Lease";
        if (Code == LeaseCommunications.Statement)
            return new ScenarioData(display, [recipient]);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var page = await statements.GetPageAsync(new TenantStatementQuery(request.Target.Id, null, today, 0, 1), ct);
        var balance = page.Totals.ClosingBalance;
        if (balance <= 0)
            throw new NgbArgumentInvalidException("lease", "There is no outstanding balance for this lease.");

        return new ScenarioData(display, [recipient], balance.ToString("0.00", CultureInfo.InvariantCulture), currency,
            AsOf: today);
    }
}

internal sealed class TenantStatementWorkbook(IExternalReportDownloadService downloads) : ICommunicationWorkbook
{
    public string Code => LeaseCommunications.Statement;

    public async Task<string> GenerateAsync(PrepareCommunicationDto request, Stream destination, CancellationToken ct)
    {
        if (request.From is not { } from || request.To is not { } to || from > to)
            throw new NgbArgumentInvalidException("period", "Select a valid statement period.");

        var export = new ReportExportRequestDto(
            Filters: new Dictionary<string, ReportFilterValueDto>
            {
                ["lease_id"] = new(JsonSerializer.SerializeToElement(request.Target.Id))
            },
            Parameters: new Dictionary<string, string>
            {
                ["from_utc"] = from.ToString("O"),
                ["to_utc"] = to.ToString("O")
            });

        await using var download = await downloads.PrepareExternalAsync(PropertyManagementCodes.TenantStatement, export, Project, ct);
        await download.WriteAsync(destination, ct);
        return $"TenantStatement-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx";
    }

    internal static ReportSheetRowDto Project(ReportSheetDto sheet, ReportSheetRowDto row)
    {
        if (sheet.Columns.Count != 7 || row.Cells.Count != 7 || sheet.Columns[3].Code != "description"
            || sheet.Columns[2].Code != "entry_type")
            throw new NgbConfigurationViolationException("Unexpected external statement columns.");

        var cells = row.Cells.Select(cell => cell with { Action = null }).ToArray();
        cells[3] = new ReportCellDto(JsonSerializer.SerializeToElement(""), "", "string");
        return row with { Cells = cells };
    }
}
