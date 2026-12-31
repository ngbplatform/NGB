using System.Text.Json;
using FluentAssertions;
using Moq;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Contracts.Communications;
using NGB.Contracts.Metadata;
using NGB.Contracts.Services;
using NGB.CRM.Runtime.Communications;
using NGB.Persistence.Catalogs;
using NGB.Runtime.Security;

namespace NGB.CRM.Runtime.Tests.Communications;

public sealed class QuoteScenarioTests
{
    private static readonly PrepareCommunicationDto Request = new(
        new BusinessObjectRef(BusinessObjectKind.Document, CrmCodes.Quote, Guid.NewGuid()), QuoteCommunications.Proposal);

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"amount":"1"}""")]
    [InlineData("""{"amount":1e80}""")]
    [InlineData("""{"amount":1}""")]
    [InlineData("""{"amount":1,"currency":1}""")]
    [InlineData("""{"amount":1,"currency":" "}""")]
    public async Task Proposal_requires_a_decimal_amount_and_a_currency(string? json)
    {
        var fields = json is null ? null : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
        var scenario = Create(new RecordPayload(fields), null, new Mock<ICatalogService>(MockBehavior.Strict));

        var result = await scenario.ResolveAsync(Request, false, default);

        result.Active.Should().BeFalse();
        result.Recipients.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, null, "Quote")]
    [InlineData("bad-id", "Estimate", "Estimate")]
    [InlineData("90e417f1-7599-4e98-9bfd-426f9ee8acea", null, "Quote")]
    public async Task Missing_or_unusable_contact_never_becomes_a_recipient(string? contact, string? display, string expected)
    {
        var fields = new Dictionary<string, JsonElement>
        {
            ["amount"] = JsonSerializer.SerializeToElement(3),
            ["currency"] = JsonSerializer.SerializeToElement("USD"),
            ["contact_id"] = JsonSerializer.SerializeToElement(contact)
        };
        var catalogs = new Mock<ICatalogService>(MockBehavior.Strict);
        if (Guid.TryParse(contact, out var id))
            catalogs.Setup(x => x.GetByIdAsync(CrmCodes.Contact, id, default)).ReturnsAsync(new CatalogItemDto(id, null, new(), false, false));

        var scenario = Create(new RecordPayload(fields), display, catalogs);
        var result = await scenario.ResolveAsync(Request, false, default);

        result.Display.Should().Be(expected);
        result.Amount.Should().Be("3.00");
        result.Recipients.Should().BeEmpty();
    }

    private static QuoteScenario Create(RecordPayload payload, string? display, Mock<ICatalogService> catalogs)
    {
        var documents = new Mock<IDocumentService>();
        documents.Setup(x => x.GetByIdAsync(CrmCodes.Quote, Request.Target.Id, default))
            .ReturnsAsync(new DocumentDto(Request.Target.Id, display, payload, DocumentStatus.Posted, false));
        var access = new Mock<INgbAccessChecker>();
        access.SetReturnsDefault(Task.FromResult(true));
        return new QuoteScenario(documents.Object, catalogs.Object, Mock.Of<ICatalogRepository>(), access.Object);
    }
}
