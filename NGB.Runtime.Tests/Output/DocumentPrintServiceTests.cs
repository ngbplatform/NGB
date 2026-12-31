using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Moq;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Common;
using NGB.Contracts.Metadata;
using NGB.Contracts.Services;
using NGB.Core.Security;
using NGB.Definitions;
using NGB.Metadata.Base;
using NGB.Runtime.Output;
using NGB.Runtime.Reporting;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Output;

public sealed class DocumentPrintServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Workbook_preserves_the_document_number_and_part_totals(bool injectExporter)
    {
        var payload = new RecordPayload(Parts: new Dictionary<string, RecordPartPayload>
        {
            ["lines"] = new([Fields(("item", "Notebook"), ("qty", 3)), Fields(("item", "Marker"), ("qty", 8))])
        });
        var document = new DocumentDto(Guid.NewGuid(), "Northwind", payload, DocumentStatus.Posted, false, "SO-10");
        var service = Create(document, exporter: injectExporter ? new ReportXlsxExportService() : null);
        using var output = new MemoryStream();

        await service.WriteAsync("order", document.Id, output, default);

        using var book = new ZipArchive(output);
        using var stream = book.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XElement.Load(stream);
        var rows = sheet.Descendants(WorkbookFixture.Sheet + "row").ToArray();
        Assert.Contains("SO-10", rows.First().Value);
        Assert.Contains(rows, row => row.Value.Contains("Notebook"));
        Assert.Equal("11", rows.Last().Descendants(WorkbookFixture.Sheet + "v").Single().Value);
    }

    [Fact]
    public async Task Workbook_without_a_print_template_fails_before_writing()
    {
        var document = new DocumentDto(Guid.NewGuid(), "Order", new(), DocumentStatus.Draft, false);
        using var output = new MemoryStream();
        var service = Create(document, withTemplate: false);

        await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => service.WriteAsync("order", document.Id, output, default));
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData("Order for Northwind", "SO-10", "Order for Northwind")]
    [InlineData(null, "SO-10", "SO-10")]
    [InlineData(null, null, "order")]
    public async Task Universal_preview_keeps_the_authorized_document_and_chooses_its_title(
        string? display, string? number, string title)
    {
        var document = new DocumentDto(Guid.NewGuid(), display, new(), DocumentStatus.Draft, false, number);
        var service = Create(document, withTemplate: false);
        var preview = await service.PrepareAsync("order", document.Id, default);

        Assert.Equal(title, preview.Title);
        Assert.Same(document, preview.Document);
        Assert.Null(preview.Sheet);
    }

    [Fact]
    public async Task Binds_each_part_to_its_own_rows_and_repeats_only_its_registered_header()
    {
        var payload = new RecordPayload(Fields(("memo", "Deliver Thursday")), new Dictionary<string, RecordPartPayload>
        {
            ["lines"] = new([Fields(("item", "Notebook"), ("qty", 3)), Fields(("item", "Marker"), ("qty", 8))]),
            ["notes"] = new([Fields(("note", "Ring reception"))])
        });
        var document = new DocumentDto(Guid.NewGuid(), "Northwind", payload, DocumentStatus.Posted, false, "SO-10");
        var preview = await Create(document).PrepareAsync("order", document.Id, default);

        Assert.Null(preview.Document);
        var sections = preview.Sheet!.Sections;
        Assert.Equal(5, sections.Count);
        Assert.Equal(["SO-10", "Posted"], sections[0].Rows[0].Cells.Select(cell => cell.Text));
        Assert.Equal("Delivery note", sections[0].Rows[1].Cells[0].Text);
        Assert.Equal(["Item", "Quantity"], sections[1].Header.Single().Cells.Select(cell => cell.Text));
        Assert.Equal(["Notebook", "3", "Marker", "8"], sections[1].Rows.SelectMany(row => row.Cells).Select(cell => cell.Text));
        Assert.Empty(sections[2].Header);
        Assert.Equal("Ring reception", sections[2].Rows.Single().Cells.First().Text);
        Assert.Equal(["Northwind", "Deliver Thursday"], sections[3].Rows.Single().Cells.Select(cell => cell.Text));
        Assert.Equal(["Total:", "11"], sections[4].Rows.Single().Cells.Select(cell => cell.Text));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Empty_or_absent_parts_preserve_the_form_and_leave_missing_values_blank(bool omitParts)
    {
        var payload = new RecordPayload(Parts: omitParts ? null : new Dictionary<string, RecordPartPayload>());
        var document = new DocumentDto(Guid.NewGuid(), null, payload, DocumentStatus.Draft, false);
        var preview = await Create(document).PrepareAsync("order", document.Id, default);

        var sections = preview.Sheet!.Sections;
        Assert.Empty(sections[1].Rows);
        Assert.Empty(sections[2].Rows);
        Assert.All(sections[3].Rows.Single().Cells, cell => Assert.Empty(cell.Text));
        Assert.Equal("0", sections[4].Rows.Single().Cells.Last().Text);
    }

    [Fact]
    public async Task Part_total_skips_null_and_missing_values()
    {
        var payload = new RecordPayload(Parts: new Dictionary<string, RecordPartPayload>
        {
            ["lines"] = new([Fields(("qty", 6)), Fields(("qty", null)), Fields(("item", "Marker"))])
        });
        var document = new DocumentDto(Guid.NewGuid(), "Order", payload, DocumentStatus.Draft, false);
        var preview = await Create(document).PrepareAsync("order", document.Id, default);

        Assert.Equal("6", preview.Sheet!.Sections.Last().Rows.Single().Cells.Last().Text);
    }

    [Theory]
    [InlineData(true, "cell limit")]
    [InlineData(false, "text limit")]
    public async Task Oversized_parts_and_field_values_are_refused_before_returning_a_partial_preview(
        bool manyRows, string limit)
    {
        var payload = manyRows
            ? new RecordPayload(Parts: new Dictionary<string, RecordPartPayload>
            {
                ["lines"] = new(Enumerable.Repeat(Fields(("qty", 1)), 50_001).ToArray())
            })
            : new RecordPayload(Fields(("memo", new string('x', 2_000_001))));
        var document = new DocumentDto(Guid.NewGuid(), null, payload, DocumentStatus.Draft, false);
        var service = Create(document);
        var error = await Assert.ThrowsAsync<NgbArgumentInvalidException>(() =>
            service.PrepareAsync("order", document.Id, default));

        Assert.Contains(limit, error.Message);
    }

    [Fact]
    public async Task Refused_print_permission_never_reads_the_document()
    {
        var access = new Mock<INgbAccessChecker>();
        access.Setup(x => x.RequireAsync(NgbResourceKinds.Document, "order", NgbPermissionActions.Print, default))
            .ThrowsAsync(new UnauthorizedAccessException());
        var documents = new Mock<IDocumentService>(MockBehavior.Strict);
        var service = new DocumentPrintService(documents.Object, access.Object, new(new DefinitionsBuilder().Build()));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareAsync("order", Guid.NewGuid(), default));
        access.Verify(x => x.RequireAsync(NgbResourceKinds.Document, "order", NgbPermissionActions.View, default), Times.Once);
        documents.VerifyNoOtherCalls();
    }

    private static IReadOnlyDictionary<string, JsonElement> Fields(params (string Key, object? Value)[] values)
        => values.ToDictionary(item => item.Key, item => JsonSerializer.SerializeToElement(item.Value));

    private static DocumentPrintService Create(DocumentDto document, bool withTemplate = true,
        ReportXlsxExportService? exporter = null)
    {
        var definitions = new DefinitionsBuilder();
        definitions.AddDocument("order", builder => builder.Metadata(new("order", [
            new("test_order", TableKind.Head, [new("memo", ColumnType.String)]),
            new("test_order_lines", TableKind.Part, [new("item", ColumnType.String), new("qty", ColumnType.Int32)], PartCode: "lines"),
            new("test_order_notes", TableKind.Part, [new("note", ColumnType.String)], PartCode: "notes")
        ])));
        if (withTemplate)
            definitions.AddOutputTemplate<DocumentPrintServiceTests>(OutputTemplateKind.DocumentPrint, "order", "Tests.Order.xlsx");

        var documents = new Mock<IDocumentService>(MockBehavior.Strict);
        documents.Setup(x => x.GetByIdAsync("order", document.Id, default)).ReturnsAsync(document);
        return new(documents.Object, Mock.Of<INgbAccessChecker>(), new(definitions.Build()), exporter);
    }
}
