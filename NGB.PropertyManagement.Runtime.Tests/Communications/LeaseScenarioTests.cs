using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Contracts.Communications;
using NGB.Contracts.Metadata;
using NGB.Contracts.Reporting;
using NGB.Contracts.Services;
using NGB.Persistence.Catalogs;
using NGB.PropertyManagement.Reporting;
using NGB.PropertyManagement.Runtime.Communications;
using NGB.PropertyManagement.Runtime.Policy;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.PropertyManagement.Runtime.Tests.Communications;

public sealed class LeaseScenarioTests
{
    private static readonly PrepareCommunicationDto Request = new(
        new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, Guid.NewGuid()), LeaseCommunications.Statement);

    [Theory]
    [InlineData("US")]
    [InlineData("eur")]
    public void Registration_rejects_invalid_currency_codes(string currency)
    {
        Assert.Throws<NgbConfigurationViolationException>(() => new ServiceCollection().AddLeaseCommunications(currency));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"parties":{"rows":[]}}""")]
    [InlineData("""{"parties":{"rows":[{"is_primary":true,"role":"Other"}]}}""")]
    [InlineData("""{"parties":{"rows":[{"is_primary":true,"role":"PrimaryTenant"}]}}""")]
    public async Task Statement_requires_one_primary_tenant_with_a_party_reference(string? json)
    {
        var parts = json is null ? null : JsonSerializer.Deserialize<Dictionary<string, RecordPartPayload>>(json, JsonSerializerOptions.Web);
        var scenario = Create(new RecordPayload(Parts: parts), LeaseCommunications.Statement);
        var error = await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => scenario.ResolveAsync(Request, false, default));
        error.ParamName.Should().Be("lease");
    }

    [Fact]
    public async Task Unnamed_lease_without_contact_details_has_no_email_and_cannot_remind_at_zero_balance()
    {
        var row = new Dictionary<string, JsonElement>
        {
            ["role"] = JsonSerializer.SerializeToElement("PrimaryTenant"),
            ["is_primary"] = JsonSerializer.SerializeToElement(true),
            ["party_id"] = JsonSerializer.SerializeToElement(Guid.NewGuid())
        };
        var payload = new RecordPayload(Parts: new Dictionary<string, RecordPartPayload> { ["parties"] = new([row]) });
        var result = await Create(payload, LeaseCommunications.Statement).ResolveAsync(Request, false, default);
        result.Display.Should().Be("Lease");
        result.Recipients.Single().Address.Should().BeNull();

        var reminder = Create(payload, LeaseCommunications.Reminder);
        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() =>
            reminder.ResolveAsync(Request with { Definition = reminder.Code }, false, default));
    }

    [Theory]
    [InlineData(6, 7, "description", "entry_type")]
    [InlineData(7, 6, "description", "entry_type")]
    [InlineData(7, 7, "memo", "entry_type")]
    [InlineData(7, 7, "description", "type")]
    public void Unexpected_statement_columns_are_never_exported(int columns, int cells, string description, string type)
    {
        var codes = new[] { "date", "number", type, description, "debit", "credit", "balance" };
        var sheet = new ReportSheetDto(codes.Take(columns).Select(code => new ReportSheetColumnDto(code, code, "string")).ToArray(), []);
        var row = new ReportSheetRowDto(ReportRowKind.Detail, new ReportCellDto[cells]);

        Assert.Throws<NgbConfigurationViolationException>(() => TenantStatementWorkbook.Project(sheet, row));
    }

    private static LeaseScenario Create(RecordPayload payload, string code)
    {
        var documents = new Mock<IDocumentService>();
        documents.Setup(x => x.GetByIdAsync(PropertyManagementCodes.Lease, Request.Target.Id, default))
            .ReturnsAsync(new DocumentDto(Request.Target.Id, null, payload, DocumentStatus.Posted, false));
        var catalogs = new Mock<ICatalogService>();
        catalogs.Setup(x => x.GetByIdAsync(PropertyManagementCodes.Party, It.IsAny<Guid>(), default))
            .ReturnsAsync(new CatalogItemDto(Guid.NewGuid(), "Tenant", new(), false, false));
        var parties = new Mock<IPropertyManagementPartyReader>();
        parties.Setup(x => x.TryGetAsync(It.IsAny<Guid>(), default))
            .ReturnsAsync(new PropertyManagementParty(Guid.NewGuid(), "Tenant", true, false, false));
        var statements = new Mock<ITenantStatementReader>();
        statements.Setup(x => x.GetPageAsync(It.IsAny<TenantStatementQuery>(), default))
            .ReturnsAsync(new TenantStatementPage([], 0, new(null, default, 0, 0, 0, 0)));

        return new LeaseScenario(code, "USD", documents.Object, catalogs.Object, Mock.Of<ICatalogRepository>(),
            parties.Object, statements.Object, Mock.Of<INgbAccessChecker>(), TimeProvider.System);
    }
}
