using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Contracts.Reporting;
using NGB.Core.Security;
using NGB.Runtime.Documents;
using NGB.Runtime.Security;
using NGB.Trade.Api.IntegrationTests.Infrastructure;
using NGB.Trade.Runtime;
using Xunit;

namespace NGB.Trade.Api.IntegrationTests.Reporting;

[Collection(TradePostgresCollection.Name)]
public sealed class TradeOutputAndReferencesTests(TradePostgresFixture fixture) : IAsyncLifetime
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly Mock<IPermissionSnapshotProvider> _permissions = new();
    private readonly Guid _userId = Guid.NewGuid();

    public Task InitializeAsync() => fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(TradeCodes.SalesInvoice, "Northwind replenishment", "Northwind Retail", "Alpha Widget", 160)]
    [InlineData(TradeCodes.PurchaseReceipt, "Initial stock from Acme Supply", "Acme Supply", "Bravo Gadget", 380)]
    [InlineData(TradeCodes.CustomerPayment, "Northwind payment", "Northwind Retail", "Amount received", 160)]
    [InlineData(TradeCodes.CustomerReturn, "Northwind partial return", "Northwind Retail", "Alpha Widget", 10)]
    [InlineData(TradeCodes.InventoryTransfer, "Rebalance fast movers", "Bravo Gadget", "Charlie Cable", 20)]
    public async Task Print_renders_posted_document_and_its_authoritative_values(
        string type, string notes, string label, string detail, int amount)
    {
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<ITradeDemoSeedService>().EnsureDemoAsync();
        var documents = services.GetRequiredService<IDocumentService>();
        var page = await documents.GetPageAsync(type, new PageRequestDto(0, 10, null), default);
        var record = page.Items.Single(item => item.Payload.Fields!["notes"].GetString() == notes);
        (await documents.GetTypeMetadataAsync(type, default)).HasPrintTemplate.Should().BeTrue();

        var result = await services.GetRequiredService<IDocumentPrintService>().PrepareAsync(type, record.Id, default);
        result.Document.Should().BeNull();
        var cells = result.Sheet!.Sections.SelectMany(section => section.Rows).SelectMany(row => row.Cells).ToArray();
        cells.Select(c => c.Text).Should().Contain(new[] { record.Number!, notes, label, detail });
        cells.Should().Contain(c => IsNumber(c.Text, amount));
        cells.Should().Contain(c => c.ColumnSpan == 4);
        cells.Should().OnlyContain(c => c.Style >= 0 && c.Style < result.Sheet.Styles.Count);
        var sheet = result.Sheet;
        var footer = sheet.Sections.Last().Rows;
        var blankRowsBeforeNotes = type == TradeCodes.InventoryTransfer ? 1 : 2;
        footer.Should().HaveCount(blankRowsBeforeNotes + 1);
        footer.SkipLast(1).SelectMany(row => row.Cells).Should().OnlyContain(cell => cell.Text == "");
        footer.Last().Cells.First().Text.Should().Be("Notes");

        if (type != TradeCodes.CustomerPayment)
        {
            var table = sheet.Sections.Single(section => section.Header.Count > 0);
            foreach (var row in table.Header.Concat(table.Rows))
            {
                foreach (var cell in row.Cells)
                {
                    var style = sheet.Styles[cell.Style];
                    (style.LeftBorder && style.RightBorder && style.TopBorder && style.BottomBorder).Should().BeTrue();
                }
                row.Cells.Skip(1).Should().OnlyContain(cell => sheet.Styles[cell.Style].Alignment == "right");
            }
            var total = sheet.Sections[^2].Rows.Single().Cells;
            total.Select(cell => cell.Text).Take(3).Should().Equal("", "", "Total:");
            total.Should().OnlyContain(cell => sheet.Styles[cell.Style].Fill == null);
            total.Skip(2).Should().OnlyContain(cell => sheet.Styles[cell.Style].Bold && sheet.Styles[cell.Style].Alignment == "right");
            if (type == TradeCodes.InventoryTransfer)
            {
                table.Header.Single().Cells.Last().Text.Should().Be("Quantity");
                var persisted = await documents.GetByIdAsync(type, record.Id, default);
                var quantity = persisted.Payload.Parts!["lines"].Rows.Sum(row => row["quantity"].GetDecimal());
                IsNumber(total.Last().Text, quantity).Should().BeTrue();
            }
        }
        (await documents.GetByIdAsync(type, record.Id, default)).Status.Should().Be(record.Status);
    }

    [Theory]
    [InlineData(TradeCodes.CurrentItemPricesReport, "Current Item Prices", "Alpha Widget", 10)]
    [InlineData(TradeCodes.InventoryBalancesReport, "Inventory Balances", "Alpha Widget", 33)]
    [InlineData(TradeCodes.SalesByCustomerReport, "Sales by Customer", "Northwind Retail", 150)]
    public async Task Download_writes_named_heading_and_typed_posted_values(
        string code, string heading, string label, int value)
    {
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var seed = await services.GetRequiredService<ITradeDemoSeedService>().EnsureDemoAsync();
        var day = seed.AsOfUtc.ToString("yyyy-MM-dd");
        var parameters = code switch
        {
            TradeCodes.SalesByCustomerReport => new Dictionary<string, string>
            {
                ["from_utc"] = seed.AsOfUtc.ToString("yyyy-MM-01"),
                ["to_utc"] = day
            },
            TradeCodes.InventoryBalancesReport => new Dictionary<string, string> { ["as_of_utc"] = day },
            _ => null
        };
        var downloads = services.GetRequiredService<IReportDownloadService>();
        await using var download = await downloads.PrepareAsync(code, new ReportExportRequestDto(Parameters: parameters), default);
        using var output = new MemoryStream();
        await download.WriteAsync(output, default);
        output.Position = 0;

        using var package = new ZipArchive(output, ZipArchiveMode.Read);
        using var sheet = package.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var worksheet = XElement.Load(sheet);
        var rows = worksheet.Descendants(Spreadsheet + "row").ToArray();
        rows[0].Value.Should().Be(heading);
        var matching = rows.Where(row => row.Descendants(Spreadsheet + "t").Any(t => t.Value == label)).ToArray();
        matching.Should().NotBeEmpty();
        matching.SelectMany(row => row.Elements(Spreadsheet + "c")).Should().Contain(c =>
            c.Element(Spreadsheet + "v") != null && IsNumber(c.Element(Spreadsheet + "v")!.Value, value));
        worksheet.Descendants(Spreadsheet + "pageSetup").Should().ContainSingle();
        worksheet.Descendants(Spreadsheet + "f").Should().BeEmpty();
    }

    [Fact]
    public async Task Where_used_pages_and_searches_only_visible_owners_and_collapses_mirrors()
    {
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<ITradeDemoSeedService>().EnsureDemoAsync();
        var documents = services.GetRequiredService<IDocumentService>();
        var invoices = await documents.GetPageAsync(TradeCodes.SalesInvoice, new PageRequestDto(0, 10, null), default);
        var invoice = invoices.Items.Single(x => x.Payload.Fields!["notes"].GetString() == "Northwind replenishment");
        var target = new BusinessObjectRef(BusinessObjectKind.Document, TradeCodes.SalesInvoice, invoice.Id);
        var usage = services.GetRequiredService<IReferenceUsageService>();
        var first = await usage.GetAsync(target, null, 1, null, default);
        var second = await usage.GetAsync(target, null, 1, first.NextCursor, default);
        first.NextCursor.Should().NotBeNullOrEmpty();
        second.NextCursor.Should().BeNull();
        first.Total.Should().Be(2);
        first.Groups.Select(group => group.Count).Should().Equal(1, 1);
        second.Groups.Should().Equal(first.Groups);
        var owners = first.Items.Concat(second.Items).ToArray();
        owners.Select(x => x.Source.TypeCode).Should().Equal(TradeCodes.CustomerPayment, TradeCodes.CustomerReturn);
        foreach (var owner in owners)
        {
            owner.Status.Should().Be("Posted");
            owner.Locations.Should().ContainSingle().Which.Should().Be(new ReferenceUsageLocation("Related Sales Invoice", 1));
        }

        var found = await usage.GetAsync(target, second.Items.Single().Display, 10, null, default);
        found.Total.Should().Be(1);
        found.Groups.Should().ContainSingle().Which.TypeCode.Should().Be(TradeCodes.CustomerReturn);
        found.Items.Select(x => x.Source).Should().Equal(second.Items.Single().Source);

        SetPermissions(false,
            new(NgbResourceKinds.Document, TradeCodes.SalesInvoice, NgbPermissionActions.View),
            new(NgbResourceKinds.Document, TradeCodes.SalesInvoice, NgbPermissionActions.ViewWhereUsed),
            new(NgbResourceKinds.Document, TradeCodes.CustomerReturn, NgbPermissionActions.View));
        var limited = await usage.GetAsync(target, null, 1, null, default);
        limited.Total.Should().Be(1);
        limited.Groups.Should().ContainSingle().Which.TypeCode.Should().Be(TradeCodes.CustomerReturn);
        limited.Items.Select(x => x.Source).Should().Equal(second.Items.Single().Source);
        limited.NextCursor.Should().BeNull();
        (await usage.GetAsync(target, first.Items.Single().Display, 1, null, default)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Where_used_counts_one_payment_with_both_a_field_and_an_independent_relationship()
    {
        using var host = CreateHost();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<ITradeDemoSeedService>().EnsureDemoAsync();
        var documents = services.GetRequiredService<IDocumentService>();
        var payments = await documents.GetPageAsync(TradeCodes.CustomerPayment, new PageRequestDto(0, 10, null), default);
        var payment = payments.Items.Single(item => item.Payload.Fields!["notes"].GetString() == "Northwind payment");
        var invoiceId = payment.Payload.Fields!["sales_invoice_id"].GetProperty("id").GetGuid();

        var lifecycle = services.GetRequiredService<IDocumentSystemLifecycleService>();
        await lifecycle.UnpostAsync(TradeCodes.CustomerPayment, payment.Id, default);
        var relationships = services.GetRequiredService<IDocumentRelationshipService>();
        await relationships.CreateAsync(payment.Id, invoiceId, "created_from");

        var usage = services.GetRequiredService<IReferenceUsageService>();
        var target = new BusinessObjectRef(BusinessObjectKind.Document, TradeCodes.SalesInvoice, invoiceId);
        var page = await usage.GetAsync(target, payment.Number, 1, null, default);

        page.Total.Should().Be(1);
        page.NextCursor.Should().BeNull();
        var owner = page.Items.Should().ContainSingle().Which;
        owner.Source.Id.Should().Be(payment.Id);
        owner.Locations.Should().BeEquivalentTo(new[]
        {
            new ReferenceUsageLocation("Related Sales Invoice", 1),
            new ReferenceUsageLocation("Created from", 1)
        });
    }

    private IHost CreateHost()
    {
        SetPermissions(true);
        return TradeHostFactory.Create(fixture.ConnectionString, services => services.AddSingleton(_permissions.Object));
    }

    private void SetPermissions(bool administrator, params NgbPermissionKey[] permissions)
    {
        var snapshot = new PermissionSnapshot(_userId, "trade-reader", true, true, administrator, 1, permissions);
        _permissions.Setup(x => x.GetCurrentAsync(It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
    }

    private static bool IsNumber(string text, decimal value)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) && parsed == value;
}
