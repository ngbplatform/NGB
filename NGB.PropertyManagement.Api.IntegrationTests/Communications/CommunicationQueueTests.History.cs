using System.Diagnostics;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.Runtime.Communications;
using NGB.Testing.Reporting;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class CommunicationQueueTests
{
    [Theory]
    [InlineData(10000)]
    [InlineData(100000)]
    public async Task History_seeks_across_equal_timestamps_and_isolates_recipients(int size)
    {
        var script = Environment.GetEnvironmentVariable("NGB_COMMUNICATIONS_K6");
        await using var factory = new PmApiFactory(fixture, new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true"
        });
        if (!string.IsNullOrEmpty(script))
            factory.UseKestrel(0);

        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var queue = Queue(services);
        var history = services.GetRequiredService<ICommunicationHistoryRepository>();
        var expected = new HashSet<Guid>();
        var watch = Stopwatch.StartNew();
        var recipient = Guid.NewGuid();
        for (var index = 0; index < size / 2000; index++)
        {
            var command = Request(2000);
            var targets = command.Targets.ToArray();
            targets[0] = targets[0] with { Id = recipient };
            var receipt = await queue.EnqueueAsync(command with { Targets = targets }, default);
            expected.UnionWith(receipt.DeliveryIds);
        }

        output.WriteLine($"Enqueued {size} in {watch.Elapsed.TotalMilliseconds:F1} ms");
        expected.Count.Should().Be(size);
        var wide = new HistoryScope("system", null, true, false, false, [], []);
        var narrow = wide with { ViewAll = false, UserId = recipient };
        var start = new HistoryQuery(wide, new(), null, null, null, null, null);
        var restricted = start with { Scope = narrow };
        var visible = await history.SearchAsync(restricted, default);
        visible.Should().HaveCount(size / 2000).And.OnlyContain(x => x.RecipientId == recipient);

        var page = start;
        var deep = start;
        var first = new List<HistoryRecord>();
        for (var remaining = size; remaining > 0; remaining -= 50)
        {
            var rows = await history.SearchAsync(page, default);
            rows.Count.Should().Be(Math.Min(51, remaining));
            if (remaining == size)
                first.AddRange(rows.Take(50));
            if (remaining == 100)
                deep = page;

            foreach (var row in rows.Take(50))
            {
                if (row.Body is not null || row.Html is not null || !expected.Remove(row.Id))
                    Assert.Fail("History must omit content and return each delivery exactly once.");
            }
            page = start with { AfterId = rows[49].Id, AfterUtc = rows[49].CreatedAtUtc };
        }

        expected.Should().BeEmpty();
        var ascending = start with
        {
            Filters = new(Ascending: true),
            AfterId = first[49].Id,
            AfterUtc = first[49].CreatedAtUtc
        };
        var reverse = await history.SearchAsync(ascending, default);
        reverse.Select(x => x.Id).Should().Equal(first.Take(49).Reverse().Select(x => x.Id));
        await MeasureAsync("first", start);
        await MeasureAsync("deep", deep);
        await MeasureAsync("recipient", restricted);

        if (!string.IsNullOrEmpty(script))
        {
            var rare = start with { Filters = new(Search: "TEST2000@") };
            var missing = start with { Filters = new(Search: "missing%_match") };
            (await history.SearchAsync(rare, default)).Should().HaveCount(size / 2000);
            (await history.SearchAsync(missing, default)).Should().BeEmpty();
            await MeasureAsync("rare", rare);
            await MeasureAsync("missing", missing);
            await MeasureAsync("broad", start with { Filters = new(Search: "example.org") });
            await RunLoadAsync(factory, script, size);
            await MeasureHealthAsync();
        }

        async Task MeasureHealthAsync()
        {
            var reader = services.GetRequiredService<ICommunicationHealthReader>();
            var sms = new CommunicationProvider(NotificationDeliveryChannel.Sms, "sms", "test");
            var smsQueue = ActivatorUtilities.CreateInstance<CommunicationQueue>(services,
                new CommunicationProviders([sms]), TimeProvider.System);
            var text = Request(100);
            await smsQueue.EnqueueAsync(text with
            {
                Channel = sms.Channel,
                Targets = text.Targets.Select((target, index) => target with
                {
                    Address = $"+12025550{index:000}",
                    Content = target.Content with { Html = null }
                }).ToArray()
            }, default);
            var timed = new List<double>();
            for (var i = 0; i < 103; i++)
            {
                using var probe = new ReportPerformanceProbe("communications", "health");
                watch.Restart();
                var rows = await reader.ReadAsync([Provider, sms], DateTime.UtcNow, default);
                if (i >= 3)
                    timed.Add(watch.Elapsed.TotalMilliseconds);

                rows.Single(row => row.Channel == (int)Provider.Channel).Ready.Should().Be(size);
                rows.Single(row => row.Channel == (int)sms.Channel).Ready.Should().Be(100);
                probe.CommandCount.Should().Be(1);
            }

            timed.Sort();
            output.WriteLine($"{size} mixed health ms p50={timed[49]:F2} p95={timed[94]:F2} p99={timed[98]:F2} SQL=1");
            timed[94].Should().BeLessThan(1000);
        }

        async Task MeasureAsync(string name, HistoryQuery query)
        {
            var samples = new List<double>();
            for (var index = 0; index < 103; index++)
            {
                using var probe = string.IsNullOrEmpty(script) ? null : new ReportPerformanceProbe("communications", name);
                watch.Restart();
                await history.SearchAsync(query, default);
                if (index >= 3)
                    samples.Add(watch.Elapsed.TotalMilliseconds);

                if (probe is not null)
                    probe.CommandCount.Should().Be(1);
            }

            samples.Sort();
            output.WriteLine($"{size} {name} ms p50={samples[49]:F2} p95={samples[94]:F2} p99={samples[98]:F2}");
            if (!string.IsNullOrEmpty(script))
                samples[94].Should().BeLessThan(500);
        }
    }

    private async Task RunLoadAsync(PmApiFactory factory, string script, int size)
    {
        using var client = factory.CreateClient();
        var server = factory.Services.GetRequiredService<IServer>();
        var endpoint = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        endpoint.IsLoopback.Should().BeTrue();
        var start = new ProcessStartInfo("k6")
        {
            ArgumentList = { "run", "--quiet", "--no-usage-report", script },
            UseShellExecute = false,
            RedirectStandardOutput = true
        };
        var path = start.Environment["PATH"];
        start.Environment.Clear();
        start.Environment["PATH"] = path;
        start.Environment["HOME"] = AppContext.BaseDirectory;
        start.Environment["NGB_COMMUNICATIONS_ROWS"] = size.ToString();
        start.Environment["NGB_API_BASE_URL"] = $"http://127.0.0.1:{endpoint.Port}";
        start.Environment["NGB_LOOPBACK_TOKEN"] = client.DefaultRequestHeaders.Authorization!.Parameter;
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            var summary = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            output.WriteLine(summary);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }

        process.ExitCode.Should().Be(0);
    }
}
