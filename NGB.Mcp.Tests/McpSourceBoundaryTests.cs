using Microsoft.Extensions.Options;
using Moq;
using NGB.Accounting.Documents;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Mcp.Tools;
using Xunit;

namespace NGB.Mcp.Tests;

public sealed class McpSourceBoundaryTests
{
    [Theory]
    [InlineData(BusinessObjectKind.CatalogItem, "sample.customer", McpSourceKind.Catalog)]
    [InlineData(BusinessObjectKind.Document, "sample.order", McpSourceKind.Document)]
    [InlineData(BusinessObjectKind.GeneralJournalEntry, AccountingDocumentTypeCodes.GeneralJournalEntry, McpSourceKind.GeneralJournalEntry)]
    public async Task DirectUsageOnlyLinksTheAuthorizedOwnersReturnedOnThisPage(
        BusinessObjectKind kind, string code, McpSourceKind expected)
    {
        var target = new BusinessObjectRef(BusinessObjectKind.CatalogItem, "sample.account", Guid.NewGuid());
        var owner = new BusinessObjectRef(kind, code, Guid.NewGuid());
        var service = new Mock<IReferenceUsageService>(MockBehavior.Strict);
        var page = new ReferenceUsagePage([new(owner, "Owner", "Order 42", "Posted", [new("Customer", 1)])], null);
        service.Setup(x => x.GetAsync(target, "Order", 5, null, default)).ReturnsAsync(page);
        var links = new Mock<IMcpNgbLinkResolver>(MockBehavior.Strict);
        var url = new Uri("https://ngb.example/owner");
        links.Setup(x => x.Resolve(expected.ToCode(), code, owner.Id)).Returns(url);
        var tool = new ReferenceUsageTool(service.Object, links.Object);
        var request = new ReferenceUsageRequest(target, "Order", 5);

        var data = await tool.ExecuteAsync(request, default);
        var sources = await tool.GetSourcesAsync(request, data, default);

        Assert.Same(page, data);
        Assert.Equal(new McpReadSource(expected, code, owner.Id, "Order 42", url.AbsoluteUri), Assert.Single(sources));
        service.VerifyAll();
        links.VerifyAll();
    }

    [Theory]
    [InlineData(McpSourceKind.Catalog)]
    [InlineData(McpSourceKind.Document)]
    [InlineData(McpSourceKind.GeneralJournalEntry)]
    [InlineData(McpSourceKind.Report)]
    public async Task MissingRecordPagesDoNotInventNavigationSources(McpSourceKind kind)
    {
        var tool = new ListRecordsTool(Mock.Of<IAuthorizedCatalogReadService>(),
            Mock.Of<IAuthorizedDocumentReadService>(), Mock.Of<IAuthorizedGeneralJournalEntryReadService>());

        var sources = await tool.GetSourcesAsync(new(kind, "sample.record"), new(), default);

        Assert.Empty(sources);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingRecordOrDisplayCannotBecomeAVerifiedSource(bool hasSource)
    {
        var tool = new GetRecordTool(Mock.Of<IAuthorizedCatalogReadService>(), Mock.Of<IAuthorizedDocumentReadService>(),
            Mock.Of<IAuthorizedGeneralJournalEntryReadService>(), Mock.Of<IRecordReadScopeFactory>(),
            Options.Create(new McpReadOptions()), Mock.Of<IMcpNgbLinkResolver>());
        var id = Guid.NewGuid();
        var result = new RecordResult(Source: hasSource ? new(McpSourceKind.Catalog, "sample.record", id, null) : null);

        var sources = await tool.GetSourcesAsync(new(McpSourceKind.Catalog, "sample.record", id), result, default);

        Assert.Empty(sources);
    }

    [Fact]
    public async Task SearchOmitsUnsupportedSourceKindsAndBlankTitles()
    {
        var tool = new SearchTool(Mock.Of<INgbSearchService>(), Mock.Of<IMcpNgbLinkResolver>());
        var id = Guid.NewGuid();
        var result = new SearchResult(
        [
            new("unsupported", "Unknown", "unsupported", "sample.record", id, null),
            new("untitled", " ", "catalog", "sample.record", id, null),
            new("valid", "Party", "catalog", "sample.record", id, null)
        ], false, []);

        var sources = await tool.GetSourcesAsync(new("Party"), result, default);

        Assert.Equal("Party", Assert.Single(sources).Title);
    }
}
