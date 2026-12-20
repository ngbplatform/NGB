using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Contracts.Metadata;
using NGB.Contracts.Reporting;
using NGB.IntegrationTests.Content;
using NGB.Testing.Observability;
using NGB.Trade.Api.IntegrationTests.Infrastructure;
using NGB.Trade.Api.IntegrationTests.Support;
using NGB.Trade.Reporting;
using NGB.Trade.Runtime;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Trade.Api.IntegrationTests.Pricing;

[Collection(TradePostgresCollection.Name)]
public sealed class TradePricing_EndToEnd_P0Tests(TradePostgresFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task EnsureDefaults_IsIdempotent_AndExposesTradeReportDefinition()
    {
        using var host = TradeHostFactory.Create(fixture.ConnectionString);
        await using var scope = host.Services.CreateAsyncScope();

        var setup = scope.ServiceProvider.GetRequiredService<ITradeSetupService>();
        var definitions = scope.ServiceProvider.GetRequiredService<IReportDefinitionProvider>();

        var first = await setup.EnsureDefaultsAsync(CancellationToken.None);
        var second = await setup.EnsureDefaultsAsync(CancellationToken.None);

        first.CreatedCashAccount.Should().BeTrue();
        first.CreatedItemPricesReferenceRegister.Should().BeTrue();
        first.CreatedAccountingPolicy.Should().BeTrue();

        second.CreatedCashAccount.Should().BeFalse();
        second.CreatedItemPricesReferenceRegister.Should().BeFalse();
        second.CreatedAccountingPolicy.Should().BeFalse();

        second.CashAccountId.Should().Be(first.CashAccountId);
        second.ItemPricesReferenceRegisterId.Should().Be(first.ItemPricesReferenceRegisterId);
        second.AccountingPolicyCatalogId.Should().Be(first.AccountingPolicyCatalogId);

        var definition = await definitions.GetDefinitionAsync(TradeCodes.CurrentItemPricesReport, CancellationToken.None);
        definition.Name.Should().Be("Current Item Prices");
        definition.Filters.Should().HaveCount(2);
        definition.Filters.Should().OnlyContain(filter => filter.IsMulti);
        definition.Filters![0].Lookup.Should().BeOfType<CatalogLookupSourceDto>();
        ((CatalogLookupSourceDto)definition.Filters[0].Lookup!).CatalogType.Should().Be(TradeCodes.Item);
        definition.Filters[1].Lookup.Should().BeOfType<CatalogLookupSourceDto>();
        ((CatalogLookupSourceDto)definition.Filters[1].Lookup!).CatalogType.Should().Be(TradeCodes.PriceType);
    }

    [Fact]
    public async Task ItemPriceUpdate_Post_Unpost_UpdatesCurrentPricesReport()
    {
        using var host = TradeHostFactory.Create(fixture.ConnectionString, ContentIntegrationAssertions.Configure);
        await using var scope = host.Services.CreateAsyncScope();

        var setup = scope.ServiceProvider.GetRequiredService<ITradeSetupService>();
        var catalogs = scope.ServiceProvider.GetRequiredService<ICatalogService>();
        var documents = scope.ServiceProvider.GetRequiredService<IDocumentService>();
        var definitions = scope.ServiceProvider.GetRequiredService<IReportDefinitionProvider>();
        var reports = scope.ServiceProvider.GetRequiredService<IReportEngine>();

        await setup.EnsureDefaultsAsync(CancellationToken.None);

        var unitOfMeasureId = await GetCatalogIdByDisplayAsync(catalogs, TradeCodes.UnitOfMeasure, "Each");
        var retailPriceTypeId = await GetCatalogIdByDisplayAsync(catalogs, TradeCodes.PriceType, "Retail");

        var item = await catalogs.CreateAsync(
            TradeCodes.Item,
            TradePayloads.Payload(new
            {
                display = "Demo Widget",
                name = "Demo Widget",
                sku = "DW-100",
                unit_of_measure_id = unitOfMeasureId,
                default_sales_price_type_id = retailPriceTypeId,
                is_inventory_item = true,
                is_active = true
            }),
            CancellationToken.None);

        var draft = await documents.CreateDraftAsync(
            TradeCodes.ItemPriceUpdate,
            TradePayloads.Payload(
                new
                {
                    effective_date = "2026-04-15",
                    notes = "Spring pricing refresh"
                },
                TradePayloads.ItemPriceUpdateLines(
                    new TradePayloads.ItemPriceUpdateLineRow(
                        Ordinal: 1,
                        ItemId: item.Id,
                        PriceTypeId: retailPriceTypeId,
                        Currency: "usd",
                        UnitPrice: 19.95m))),
            CancellationToken.None);

        draft.Number.Should().NotBeNullOrWhiteSpace();

        await ContentIntegrationAssertions.VerifyAsync(scope.ServiceProvider, BusinessObjectKind.CatalogItem, TradeCodes.Item, item.Id);
        await ContentIntegrationAssertions.VerifyAsync(scope.ServiceProvider, BusinessObjectKind.Document, TradeCodes.ItemPriceUpdate, draft.Id);
        using var probe = new TransactionEffectsProbe();
        var posted = await documents.PostAsync(TradeCodes.ItemPriceUpdate, draft.Id, CancellationToken.None);
        posted.Status.Should().Be(DocumentStatus.Posted);
        await ContentIntegrationAssertions.VerifyAsync(scope.ServiceProvider, BusinessObjectKind.Document, TradeCodes.ItemPriceUpdate, draft.Id);

        var definition = await definitions.GetDefinitionAsync(TradeCodes.CurrentItemPricesReport, CancellationToken.None);
        var response = await reports.ExecuteAsync(
            TradeCodes.CurrentItemPricesReport,
            new ReportExecutionRequestDto(DisablePaging: true),
            CancellationToken.None);

        response.Total.Should().Be(1);
        response.Sheet.Meta!.Title.Should().Be(definition.Name);
        response.Sheet.Rows.Should().HaveCount(1);

        var row = response.Sheet.Rows.Single();
        row.Cells[0].Display.Should().Be("Demo Widget");
        row.Cells[0].Action!.CatalogType.Should().Be(TradeCodes.Item);
        row.Cells[0].Action!.CatalogId.Should().Be(item.Id);
        row.Cells[1].Display.Should().Be("Retail");
        row.Cells[1].Action!.CatalogType.Should().Be(TradeCodes.PriceType);
        row.Cells[1].Action!.CatalogId.Should().Be(retailPriceTypeId);
        row.Cells[2].Display.Should().Be("USD");
        row.Cells[3].Display.Should().Be("19.95");
        row.Cells[4].Display.Should().Be("2026-04-15");
        row.Cells[5].Display.Should().Be(posted.Display);
        var action = row.Cells[5].Action;
        action.Should().NotBeNull();
        action!.DocumentType.Should().Be(TradeCodes.ItemPriceUpdate);
        action.DocumentId.Should().Be(posted.Id);

        var wholesalePriceTypeId = await GetCatalogIdByDisplayAsync(catalogs, TradeCodes.PriceType, "Wholesale");
        var secondDraft = await documents.CreateDraftAsync(
            TradeCodes.ItemPriceUpdate,
            TradePayloads.Payload(
                new
                {
                    effective_date = "2026-04-16",
                    notes = "Wholesale pricing"
                },
                TradePayloads.ItemPriceUpdateLines(
                    new TradePayloads.ItemPriceUpdateLineRow(
                        Ordinal: 1,
                        ItemId: item.Id,
                        PriceTypeId: wholesalePriceTypeId,
                        Currency: "eur",
                        UnitPrice: 15m))),
            CancellationToken.None);
        probe.Committed("reference_register.write").Should().Be(1);
        var secondPosted = await documents.PostAsync(TradeCodes.ItemPriceUpdate, secondDraft.Id, CancellationToken.None);

        if (Testing.Reporting.ReportPerformanceProbe.Enabled)
        {
            foreach (var size in new[] { 1, 200 })
            {
                using var audit = Testing.Reporting.ReportPerformanceProbe.Begin(TradeCodes.CurrentItemPricesReport, $"populated-page-{size}");
                var sample = await reports.ExecuteAsync(TradeCodes.CurrentItemPricesReport, new ReportExecutionRequestDto(Limit: size), default);
                sample.Sheet.Rows.Should().NotBeEmpty();
                if (audit is not null) audit.Rows = sample.Sheet.Rows.Count;
            }
            using var exportAudit = Testing.Reporting.ReportPerformanceProbe.Begin(TradeCodes.CurrentItemPricesReport, "populated-export");
            await using var download = await scope.ServiceProvider.GetRequiredService<IReportDownloadService>()
                .PrepareAsync(TradeCodes.CurrentItemPricesReport, new ReportExportRequestDto(), default);
            await download.WriteAsync(Stream.Null, default);
        }

        var priceReader = scope.ServiceProvider.GetRequiredService<ITradeCurrentItemPriceReader>();
        var asOfUtc = new DateTime(2030, 4, 30, 0, 0, 0, DateTimeKind.Utc);
        var firstPricePage = await priceReader.GetCursorPageAsync(
            asOfUtc,
            [Guid.Empty, item.Id, item.Id],
            [Guid.Empty, retailPriceTypeId, wholesalePriceTypeId, retailPriceTypeId],
            cursor: null,
            limit: 1);
        firstPricePage.Total.Should().Be(2);
        firstPricePage.HasMore.Should().BeTrue();
        firstPricePage.Rows.Should().ContainSingle();

        var priceCursor = new TradeCurrentItemPricePageCursor(
            Offset: firstPricePage.Rows.Count,
            Total: firstPricePage.Total,
            AsOfUtc: asOfUtc,
            AfterItemDisplay: firstPricePage.NextAfterItemDisplay,
            AfterPriceTypeDisplay: firstPricePage.NextAfterPriceTypeDisplay,
            AfterCurrency: firstPricePage.NextAfterCurrency,
            AfterItemId: firstPricePage.NextAfterItemId,
            AfterPriceTypeId: firstPricePage.NextAfterPriceTypeId);
        var finalPricePage = await priceReader.GetCursorPageAsync(
            asOfUtc,
            [item.Id],
            [retailPriceTypeId, wholesalePriceTypeId],
            priceCursor,
            limit: 1);
        finalPricePage.Total.Should().Be(2);
        finalPricePage.HasMore.Should().BeFalse();
        finalPricePage.Rows.Should().ContainSingle();

        await ((Func<Task>)(() => priceReader.GetPageAsync(asOfUtc, null, null, -1, 1)))
            .Should().ThrowAsync<NgbArgumentOutOfRangeException>();
        await ((Func<Task>)(() => priceReader.GetPageAsync(asOfUtc, null, null, 0, 0)))
            .Should().ThrowAsync<NgbArgumentOutOfRangeException>();

        var afterUnpost = await documents.UnpostAsync(TradeCodes.ItemPriceUpdate, posted.Id, CancellationToken.None);
        afterUnpost.Status.Should().Be(DocumentStatus.Draft);
        await documents.UnpostAsync(TradeCodes.ItemPriceUpdate, secondPosted.Id, CancellationToken.None);

        var afterUnpostResponse = await reports.ExecuteAsync(
            TradeCodes.CurrentItemPricesReport,
            new ReportExecutionRequestDto(DisablePaging: true),
            CancellationToken.None);

        probe.Committed("reference_register.write").Should().Be(4);
        probe.Stages("reference_register.handler").Should().Be(4);
        probe.Stages("reference_register.write").Should().Be(4);
        probe.Stages("operational_register.write").Should().Be(0);
        probe.Stages("accounting.post").Should().Be(0);

        afterUnpostResponse.Total.Should().Be(0);
        afterUnpostResponse.Sheet.Rows.Should().BeEmpty();
    }

    private static async Task<Guid> GetCatalogIdByDisplayAsync(
        ICatalogService catalogs,
        string catalogType,
        string display)
    {
        var page = await catalogs.GetPageAsync(
            catalogType,
            new PageRequestDto(Offset: 0, Limit: 50, Search: null),
            CancellationToken.None);

        return page.Items.Single(x => string.Equals(x.Display, display, StringComparison.OrdinalIgnoreCase)).Id;
    }
}
