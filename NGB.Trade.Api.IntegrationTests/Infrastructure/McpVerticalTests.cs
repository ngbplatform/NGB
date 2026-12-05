using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Common;
using NGB.Testing.Mcp;
using NGB.Trade.Runtime;
using Xunit;

namespace NGB.Trade.Api.IntegrationTests.Infrastructure;

[Collection(TradeApiProgramEnvironmentCollection.Name)]
public sealed class McpVerticalTests
{
    [Fact]
    public async Task ActualHostExposesOnlyInstalledAuthorizedReadsThroughNativeMcpClient()
    {
        var database = new TradePostgresFixture();
        try
        {
            await database.InitializeAsync();
            var verifyBrowser = Environment.GetEnvironmentVariable("NGB_TRADE_BROWSER_ACCEPTANCE") == "1";
            var performanceDirectory = Environment.GetEnvironmentVariable("NGB_TRADE_OUTPUT_PERFORMANCE_DIR");
            using (var seedHost = TradeHostFactory.Create(database.ConnectionString,
                services => services.AddSingleton<TimeProvider>(VerticalMcpContract.Clock)))
            {
                await using var scope = seedHost.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ITradeDemoSeedService>().EnsureDemoAsync();
                if (verifyBrowser || performanceDirectory is not null)
                    await CreateLongInvoiceAsync(scope.ServiceProvider.GetRequiredService<IDocumentService>());
            }

            await VerticalMcpContract.VerifyAsync<Program>(database.ConnectionString, "trd.",
                verifyApplication: verifyBrowser ? VerifyOutputBrowserAsync : null,
                afterVerification: performanceDirectory is null ? null : api => VerifyOutputPerformanceAsync(api, performanceDirectory));
            await VerticalMcpContract.VerifyAsync<Program>(database.ConnectionString, "trd.", contentEnabled: true);
        }
        finally
        {
            await database.DisposeAsync();
        }
    }

    private static async Task CreateLongInvoiceAsync(IDocumentService documents)
    {
        var invoices = await documents.GetPageAsync(TradeCodes.SalesInvoice, new PageRequestDto(0, 10, null), default);
        var original = await documents.GetByIdAsync(TradeCodes.SalesInvoice, invoices.Items.First().Id, default);
        var fields = original.Payload.Fields!;
        var item = original.Payload.Parts!["lines"].Rows.First()["item_id"].GetProperty("id").GetGuid();
        var lines = Enumerable.Range(1, 120)
            .Select(i => new TradePayloads.SalesInvoiceLineRow(i, item, i, 10, 5, i * 10))
            .ToArray();
        await documents.CreateDraftAsync(TradeCodes.SalesInvoice, TradePayloads.Payload(new
        {
            document_date_utc = VerticalMcpContract.Clock.GetUtcNow().ToString("yyyy-MM-dd"),
            customer_id = fields["customer_id"].GetProperty("id").GetGuid(),
            warehouse_id = fields["warehouse_id"].GetProperty("id").GetGuid(),
            price_type_id = fields["price_type_id"].GetProperty("id").GetGuid(),
            notes = "Multipage print acceptance"
        }, TradePayloads.SalesInvoiceLines(lines)), default);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "NGB.sln")))
            directory = directory.Parent ?? throw new DirectoryNotFoundException("NGB solution root.");

        return directory.FullName;
    }

    private static async Task VerifyOutputPerformanceAsync(HttpClient api, string directory)
    {
        var report = Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo("k6")
        {
            WorkingDirectory = Path.Combine(RepositoryRoot(), "performance-tests"),
            UseShellExecute = false
        };
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("--quiet");
        start.ArgumentList.Add("--summary-export");
        start.ArgumentList.Add(Path.Combine(report.FullName, "trade-mixed.json"));
        start.ArgumentList.Add("ngb-trade-perf/src/tests/output-and-references.ts");
        start.Environment["NGB_API_BASE_URL"] = api.BaseAddress!.GetLeftPart(UriPartial.Authority);
        start.Environment["NGB_PERF_ACCESS_TOKEN"] = api.DefaultRequestHeaders.Authorization!.Parameter;
        start.Environment["NGB_PERF_AS_OF"] = VerticalMcpContract.Clock.GetUtcNow().ToString("yyyy-MM-dd");

        using var server = Process.GetCurrentProcess();
        var initialWorkingSet = server.WorkingSet64;
        var initialAllocation = GC.GetTotalAllocatedBytes(precise: true);
        var elapsed = Stopwatch.StartNew();
        using var load = Process.Start(start) ?? throw new InvalidOperationException("Unable to start k6.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await load.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, load.ExitCode);
            server.Refresh();
            await File.WriteAllTextAsync(Path.Combine(report.FullName, "trade-host.json"), JsonSerializer.Serialize(new
            {
                elapsedMs = elapsed.Elapsed.TotalMilliseconds,
                initialWorkingSetBytes = initialWorkingSet,
                finalWorkingSetBytes = server.WorkingSet64,
                processAllocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - initialAllocation
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            if (!load.HasExited)
                load.Kill(entireProcessTree: true);
        }
    }

    private static async Task VerifyOutputBrowserAsync(HttpClient api)
    {
        using var browser = Process.Start(new ProcessStartInfo("node", "tests/e2e/trade-output-acceptance.mjs")
        {
            WorkingDirectory = Path.Combine(RepositoryRoot(), "ui"),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Unable to start Trade browser acceptance.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var diagnostics = browser.StandardError.ReadToEndAsync(timeout.Token);
            await JsonSerializer.SerializeAsync(browser.StandardInput.BaseStream, new
            {
                origin = api.BaseAddress!.GetLeftPart(UriPartial.Authority),
                token = api.DefaultRequestHeaders.Authorization!.Parameter,
                date = VerticalMcpContract.Clock.GetUtcNow().ToString("yyyy-MM-dd")
            }, cancellationToken: timeout.Token);
            browser.StandardInput.Close();
            await browser.WaitForExitAsync(timeout.Token);
            Assert.True(browser.ExitCode == 0, await diagnostics);
        }
        finally
        {
            if (!browser.HasExited)
                browser.Kill(entireProcessTree: true);
        }
    }
}
