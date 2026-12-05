using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Xml.Linq;
using EquipmentInspection.Definitions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Common;
using NGB.Contracts.Documents;
using NGB.Contracts.Output;
using NGB.Contracts.Reporting;
using NGB.Contracts.Services;
using NGB.Definitions;
using NGB.Runtime.Documents;
using Xunit;
using static EquipmentInspection.IntegrationTests.InspectionRequests;

namespace EquipmentInspection.IntegrationTests;

public sealed class OutputTemplateTests
{
    private static readonly XNamespace Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public async Task External_document_template_prints_the_saved_inspection()
    {
        await using var host = new InspectionHost(configureServices: services =>
            services.AddSingleton<IDefinitionsContributor>(new FixtureTemplates()));
        await host.StartAsync();
        using var admin = await host.CreateClientAsync("administrator");
        var equipment = await PostAsync<CatalogItemDto>(admin, "/api/catalogs/example.equipment",
            Payload(("display", "Pressure gauge")));
        var inspection = await PostAsync<DocumentDto>(admin, "/api/documents/example.inspection",
            CompleteInspectionPayload(equipment.Id));

        var preview = await admin.GetFromJsonAsync<DocumentPrintPreview>(
            $"/api/documents/example.inspection/{inspection.Id}/print-preview", Json);
        var section = Assert.Single(preview!.Sheet!.Sections);
        Assert.Equal(["Inspection certificate", "Pressure gauge", "Passed"],
            section.Rows.Select(row => Assert.Single(row.Cells).Text).ToArray());
    }

    [Fact]
    public async Task External_report_template_preserves_groups_typed_details_and_totals()
    {
        await using var host = new InspectionHost(configureServices: services =>
            services.AddSingleton<IDefinitionsContributor>(new FixtureTemplates()));
        await host.StartAsync();
        using var admin = await host.CreateClientAsync("administrator");
        var equipment = await PostAsync<CatalogItemDto>(admin, "/api/catalogs/example.equipment",
            Payload(("display", "Pressure gauge")));
        var inspection = await PostAsync<DocumentDto>(admin, "/api/documents/example.inspection",
            CompleteInspectionPayload(equipment.Id));
        var firstDay = new DateTime(2026, 4, 4, 12, 0, 0, DateTimeKind.Utc);
        var nextDay = firstDay.AddDays(1);
        var rejected = await PostAsync<DocumentDto>(admin, "/api/documents/example.inspection",
            CompleteInspectionPayload(equipment.Id, "Rejected"));
        var passed = await PostAsync<DocumentDto>(admin, "/api/documents/example.inspection",
            CompleteInspectionPayload(equipment.Id));
        await using var scope = host.Services.CreateAsyncScope();
        var drafts = scope.ServiceProvider.GetRequiredService<IDocumentDraftService>();
        foreach (var (document, day) in new[] { (inspection, firstDay), (rejected, nextDay), (passed, nextDay) })
        {
            await drafts.UpdateDraftAsync(document.Id, number: null, dateUtc: day);
            var path = $"/api/documents/example.inspection/{document.Id}";
            var state = await admin.GetFromJsonAsync<DocumentEditorStateDto>(path + "/editor-state", Json);
            using var posted = await ExecutePostAsync(admin, path, state!.DocumentVersion, document.Id.ToString());
            await EnsureSuccessAsync(posted);
        }

        var request = new ReportExportRequestDto(Parameters: new Dictionary<string, string>
        {
            ["from_utc"] = "2026-04-04",
            ["to_utc"] = "2026-04-05"
        });
        var (summary, _) = await ExportAsync(admin, request);
        Assert.Equal("Inspection results", summary[0][0].Value);
        Assert.Collection(summary[3..],
            row => AssertCount(row, "Passed", 2),
            row => AssertCount(row, "Rejected", 1),
            row => AssertCount(row, "Total", 3));

        var (byMonth, _) = await ExportAsync(admin, request with
        {
            Layout = new ReportLayoutDto(
                RowGroups: [new ReportGroupingDto("inspection_date", ReportTimeGrain.Month)],
                Measures: [new ReportMeasureSelectionDto("inspection_count", ReportAggregationKind.Count)],
                ShowSubtotals: false, ShowGrandTotals: true)
        });
        Assert.NotEqual(summary[2][0].Value, byMonth[2][0].Value);
        Assert.Equal(5, byMonth.Length);
        AssertNumber(byMonth[3][1], 3);
        AssertCount(byMonth[4], "Total", 3);

        var (detail, styles) = await ExportAsync(admin, request with
        {
            Layout = new ReportLayoutDto(
                DetailFields: ["inspection_date", "inspection_display"],
                Sorts: [new ReportSortDto("inspection_date")],
                ShowDetails: true, ShowSubtotals: false, ShowGrandTotals: false)
        });
        Assert.Equal(["Inspection date", "Inspection"], detail[2].Select(cell => cell.Value));
        Assert.Equal(6, detail.Length);
        AssertNumber(detail[3][0], (decimal)firstDay.Date.ToOADate());
        AssertNumber(detail[4][0], (decimal)nextDay.Date.ToOADate());
        AssertNumber(detail[5][0], (decimal)nextDay.Date.ToOADate());
        Assert.All(detail[3..], row =>
        {
            var styleIndex = (int)row[0].Attribute("s")!;
            Assert.Equal(14, (int)styles[styleIndex].Attribute("numFmtId")!);
            Assert.False(string.IsNullOrWhiteSpace(row[1].Element(Spreadsheet + "is")?.Value));
        });
    }

    [Fact]
    public async Task External_lookup_is_discoverable_and_print_falls_back_without_a_template()
    {
        await using var host = new InspectionHost();
        await host.StartAsync();
        using var admin = await host.CreateClientAsync("administrator");
        using var reader = await host.CreateClientAsync("reader");
        var equipment = await PostAsync<CatalogItemDto>(admin, "/api/catalogs/example.equipment",
            Payload(("display", "Service gauge")));
        var inspection = await PostAsync<DocumentDto>(admin, "/api/documents/example.inspection",
            CompleteInspectionPayload(equipment.Id));

        var other = await PostAsync<CatalogItemDto>(admin, "/api/catalogs/example.equipment",
            Payload(("display", "Other gauge")));
        var rows = new[] { equipment.Id, other.Id, equipment.Id }
            .Select((id, index) => Payload(("line_no", index + 1), ("equipment_id", id)).Fields!)
            .ToArray();
        var checklist = await PostAsync<DocumentDto>(admin, "/api/documents/" + ChecklistDefinitions.DocumentCode,
            new RecordPayload(Parts: new Dictionary<string, RecordPartPayload>
            {
                [ChecklistDefinitions.ChecksPartCode] = new(rows)
            }));

        var path = $"/api/business-objects/where-used?kind=CatalogItem&typeCode=example.equipment&objectId={equipment.Id}";
        var references = await admin.GetFromJsonAsync<ReferenceUsagePage>(path, Json);
        Assert.Equal(2, references!.Total);
        Assert.All(references.Groups, group => Assert.Equal(1, group.Count));
        Assert.Equal(2, references.Items.Count);
        var head = Assert.Single(references.Items, source => source.Source.Id == inspection.Id);
        Assert.Equal(new ReferenceUsageLocation("Equipment", 1), Assert.Single(head.Locations));
        var part = Assert.Single(references.Items, source => source.Source.Id == checklist.Id);
        Assert.Equal(ChecklistDefinitions.DocumentCode, part.Source.TypeCode);
        Assert.Equal(new ReferenceUsageLocation("checks / Equipment", 2), Assert.Single(part.Locations));
        using var denied = await reader.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var preview = await admin.GetFromJsonAsync<DocumentPrintPreview>(
            $"/api/documents/example.inspection/{inspection.Id}/print-preview", Json);
        Assert.Null(preview!.Sheet);
        Assert.Equal(inspection.Id, preview.Document!.Id);
    }

    private static async Task<(XElement[][] Rows, XElement[] Styles)> ExportAsync(
        HttpClient admin, ReportExportRequestDto request)
    {
        using var export = await admin.PostAsJsonAsync($"/api/reports/{InspectionReports.Summary}/export/xlsx", request);
        await EnsureSuccessAsync(export);
        using var workbook = new ZipArchive(await export.Content.ReadAsStreamAsync());
        using var stream = workbook.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XElement.Load(stream);
        using var styleStream = workbook.GetEntry("xl/styles.xml")!.Open();
        var styles = XElement.Load(styleStream).Element(Spreadsheet + "cellXfs")!.Elements(Spreadsheet + "xf").ToArray();
        var rows = sheet.Descendants(Spreadsheet + "row").Select(row => row.Elements(Spreadsheet + "c").ToArray()).ToArray();
        return (rows, styles);
    }

    private static void AssertCount(XElement[] row, string label, int count)
    {
        Assert.Collection(row,
            cell => Assert.Equal(label, cell.Element(Spreadsheet + "is")?.Value),
            cell => AssertNumber(cell, count));
    }

    private static void AssertNumber(XElement cell, decimal expected)
    {
        Assert.Equal("n", (string?)cell.Attribute("t") ?? "n");
        var value = Assert.IsType<XElement>(cell.Element(Spreadsheet + "v"));
        Assert.Equal(expected, decimal.Parse(value.Value, CultureInfo.InvariantCulture));
    }

    private sealed class FixtureTemplates : IDefinitionsContributor
    {
        public void Contribute(DefinitionsBuilder builder)
        {
            builder.AddOutputTemplate<FixtureTemplates>(OutputTemplateKind.DocumentPrint,
                EquipmentDefinitions.InspectionCode, "Inspection.Output.Document.xlsx");
            builder.AddOutputTemplate<FixtureTemplates>(OutputTemplateKind.ReportExport,
                InspectionReports.Summary, "Inspection.Output.Report.xlsx");
        }
    }
}
