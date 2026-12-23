using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NGB.Hosting.AspNetCore;
using NGB.Tools.Diagnostics;
using Serilog;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class HttpExportTests
{
    private const string ControllerRoute = "/api/documents/{documentType}/{id:guid}/editor-state";

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public async Task Real_requests_export_safe_attributes_and_correlate_route_logs(string environment, bool detailed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var traces = new ConcurrentQueue<byte[]>();
        var metrics = new ConcurrentQueue<byte[]>();
        var logs = new ConcurrentQueue<byte[]>();
        var seq = new ConcurrentQueue<string>();
        var collector = WebApplication.CreateSlimBuilder();
        collector.Logging.ClearProviders();
        collector.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = collector.Build();
        receiver.MapPost("/v1/{signal}", async (HttpContext context, string signal) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, ct);
            var destination = signal switch
            {
                "traces" => traces,
                "metrics" => metrics,
                "logs" => logs,
                _ => throw new InvalidOperationException(signal)
            };
            destination.Enqueue(buffer.ToArray());
            context.Response.ContentType = "application/x-protobuf";
        });
        receiver.MapPost("/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            seq.Enqueue(await reader.ReadToEndAsync(ct));
            await context.Response.WriteAsJsonAsync(new { }, ct);
        });
        await receiver.StartAsync(ct);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var settings = builder.Configuration;
        settings["Observability:Enabled"] = "true";
        settings["Observability:Logs:Enabled"] = "true";
        settings["Observability:Metrics:Enabled"] = "true";
        settings["Observability:Otlp:Endpoint"] = receiver.Urls.Single();
        settings["Serilog:MinimumLevel:Override:Microsoft"] = "Warning";
        settings["Serilog:Using:0"] = "Serilog.Sinks.Seq";
        settings["Serilog:WriteTo:0:Name"] = "Seq";
        settings["Serilog:WriteTo:0:Args:serverUrl"] = receiver.Urls.Single();
        builder.Services.AddNgbOpenTelemetry(settings, builder.Environment);
        builder.Services.AddSingleton(new DiagnosticMcpPath());
        builder.Services.AddSignalR();
        builder.Host.AddSerilog();
        builder.Services.AddControllers().AddApplicationPart(typeof(HttpProbeController).Assembly);

        var id = Guid.NewGuid();
        var path = $"/api/documents/crm.opportunity_update/{id}/editor-state";
        const string query = "page=2&access_token=canary-query&sort=date";
        const string body = """{"name":"demo","nested":[{"password":"canary-pass","count":3}]}""";
        string connectionToken;
        await using (var app = builder.Build())
        {
            app.UseSerilogRequestLogging();
            const string assistant = "/integrations/assistant";
            app.Services.GetRequiredService<DiagnosticMcpPath>().Path = assistant;
            app.MapPost(assistant, (JsonElement message) => Results.Ok(message.GetProperty("input").GetString()));
            app.MapPost("/proxy" + assistant + "/sse", (JsonElement message) => Results.Ok(message.GetProperty("input").GetString()));
            app.MapControllers();
            app.MapHub<WorkCenterTestHub>("/hubs/work-center");
            await app.StartAsync(ct);
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            client.DefaultRequestHeaders.Add("Cookie", "session=canary-cookie");
            client.DefaultRequestHeaders.Add("Authorization", "Bearer canary-header");
            using var get = await client.GetAsync(path, ct);
            get.StatusCode.Should().Be(HttpStatusCode.OK);

            using var request = new StringContent(body, Encoding.UTF8, "application/json");
            using var post = await client.PostAsync(path + "?" + query, request, ct);
            (await post.Content.ReadAsStringAsync(ct)).Should().Be("canary-pass");

            using var json = await client.PostAsJsonAsync(path, new { name = "chunked", password = "canary-chunk" }, ct);
            (await json.Content.ReadAsStringAsync(ct)).Should().Be("canary-chunk");

            using var missing = await client.GetAsync("/missing", ct);
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

            foreach (var endpoint in new[] { assistant, "/proxy/Integrations/ASSISTANT/sse" })
            {
                using var result = await client.PostAsJsonAsync(endpoint + "?hint=canary-query", new { input = "canary-mcp" }, ct);
                (await result.Content.ReadFromJsonAsync<string>(ct)).Should().Be("canary-mcp");
            }

            const string hub = "/hubs/work-center";
            using var negotiate = await client.PostAsync(hub + "/negotiate?negotiateVersion=1", null, ct);
            using var session = await negotiate.Content.ReadFromJsonAsync<JsonDocument>(ct);
            connectionToken = session!.RootElement.GetProperty("connectionToken").GetString()!;
            connectionToken.Should().NotBeNullOrEmpty();
            var connect = hub + "?id=" + connectionToken + "&access_token=canary-access";
            using var poll = await client.GetAsync(connect, ct);
            poll.StatusCode.Should().Be(HttpStatusCode.OK);
            using var close = await client.DeleteAsync(connect, ct);
            close.EnsureSuccessStatusCode();
            await app.StopAsync(ct);
        }

        await receiver.StopAsync(ct);
        foreach (var payload in traces.Concat(logs).Concat(metrics))
            Encoding.UTF8.GetString(payload).Should().NotContain("canary").And.NotContain(connectionToken);

        var metricNames = Signals(metrics).Select(metric => metric.Text(1)).ToArray();
        metricNames.Should().Contain("http.server.request.duration").And.Contain("http.client.request.duration");
        foreach (var payload in metrics.Concat(logs))
        {
            Encoding.UTF8.GetString(payload).Should().NotContain(id.ToString()).And.NotContain("url.query")
                .And.NotContain("ngb.http.request.body").And.NotContain("page=2");
        }

        var allSpans = Signals(traces).ToArray();
        var mcp = allSpans.Where(span => HasAttribute(span, "http.route", "/integrations/assistant")
            || HasAttribute(span, "http.route", "/proxy/integrations/assistant/sse")).ToArray();
        mcp.Should().HaveCount(2);
        var exchanges = allSpans.Where(span => mcp.Any(server => server.Value(1).SequenceEqual(span.Value(1)))).ToArray();
        exchanges.Should().HaveCount(4);
        Values(exchanges, "url.path").Should().BeEmpty();
        Values(exchanges, "url.query").Should().BeEmpty();
        Values(exchanges, "ngb.http.request.body").Should().BeEmpty();
        var hubSpans = allSpans.Where(span => HasAttribute(span, "http.route", "/hubs/work-center")).ToArray();
        hubSpans.Should().Contain(span => span.Text(5) == "GET /hubs/work-center");
        Values(hubSpans, "url.query").Should().BeEmpty();
        Values(hubSpans, "ngb.http.request.body").Should().BeEmpty();
        var unmatched = allSpans.Where(span => HasAttribute(span, "url.path", "/missing")).ToArray();
        unmatched.Should().HaveCount(2);
        foreach (var span in unmatched)
        {
            Integer(span, "http.response.status_code").Should().Be(404);
            span.Text(5).Should().Be("GET");
        }

        var spans = allSpans.Where(span => HasAttribute(span, "url.path", path)).ToArray();
        spans.Should().HaveCount(6);
        var server = spans.Where(span => span.UInt64(6) == 2).ToArray();
        var clientSpans = spans.Where(span => span.UInt64(6) == 3).ToArray();
        server.Should().HaveCount(3);
        clientSpans.Should().HaveCount(3);
        clientSpans.Should().OnlyContain(span => span.Text(5) == span.Attribute(9, "http.request.method"));
        foreach (var span in server)
        {
            var method = span.Attribute(9, "http.request.method");
            span.Text(5).Should().Be($"{method} {ControllerRoute}");
            span.Attribute(9, "http.route").Should().Be(ControllerRoute);
            span.Attribute(9, "ngb.http.controller").Should().Be("HttpProbe");
            span.Attribute(9, "ngb.http.action").Should().Be(method == "GET" ? "Get" : "Post");
            clientSpans.Should().ContainSingle(client => client.Value(2).SequenceEqual(span.Value(4)));
        }

        foreach (var span in spans)
        {
            span.Attribute(9, "url.scheme").Should().Be("http");
            span.Attribute(9, "server.address").Should().Be("127.0.0.1");
            Integer(span, "server.port").Should().BePositive();
            Integer(span, "http.response.status_code").Should().Be(200);
            if (span.Attribute(9, "http.request.method") == "GET")
                Integer(span, "http.response.body.size").Should().Be(15);

            span.Children(9).Select(pair => pair.Text(1)).Should().NotContain("url.full");
        }

        var queries = Values(spans, "url.query");
        var bodies = Values(spans, "ngb.http.request.body");
        if (detailed)
        {
            queries.Should().HaveCount(2).And.OnlyContain(value => value == "page=2&access_token=[REDACTED]&sort=date");
            bodies.Should().HaveCount(4);
            bodies.Count(value => value.Contains("chunked")).Should().Be(2);
            bodies.Should().OnlyContain(value => value.Contains("[REDACTED]"));
            spans.Count(span => HasAttribute(span, "url.query", queries.First())
                && Integer(span, "http.request.body.size") == (ulong)Encoding.UTF8.GetByteCount(body)).Should().Be(2);
        }
        else
        {
            queries.Should().BeEmpty();
            bodies.Should().BeEmpty();
        }

        var events = Signals(logs).Where(item => item.Children(6).Any(pair => pair.Text(1) == "RequestRoute")
            && item.Attribute(6, "RequestRoute") == ControllerRoute).ToArray();
        events.Should().HaveCount(3);
        foreach (var item in events)
        {
            item.Attribute(6, "RequestRoute").Should().Be(ControllerRoute);
            server.Should().ContainSingle(span => span.Value(2).SequenceEqual(item.Value(10))
                && span.Value(1).SequenceEqual(item.Value(9)));
        }

        var seqEvents = string.Join("", seq);
        seqEvents.Should().Contain("RequestRoute").And.Contain(ControllerRoute)
            .And.NotContain("canary").And.NotContain(id.ToString()).And.NotContain(connectionToken);
    }

    private static IEnumerable<OtlpMessage> Signals(IEnumerable<byte[]> requests)
        => requests.SelectMany(bytes => new OtlpMessage(bytes).Children(1))
            .SelectMany(resource => resource.Children(2))
            .SelectMany(scope => scope.Children(2));

    private static string[] Values(IEnumerable<OtlpMessage> spans, string name)
        => spans.SelectMany(span => span.Children(9))
            .Where(pair => pair.Text(1) == name)
            .Select(pair => pair.Children(2).Single().Text(1))
            .ToArray();

    private static bool HasAttribute(OtlpMessage span, string name, string value)
        => Values([span], name).Contains(value);

    private static ulong Integer(OtlpMessage span, string name)
        => span.Children(9).Single(pair => pair.Text(1) == name).Children(2).Single().UInt64(3);
}

public sealed class WorkCenterTestHub : Hub;

[ApiController]
[Route("api/documents/{documentType}/{id:guid}/editor-state")]
public sealed class HttpProbeController : ControllerBase
{
    [HttpGet]
    public string Get()
    {
        const string response = "canary-response";
        Response.ContentLength = response.Length;
        return response;
    }

    [HttpPost]
    public string Post([FromBody] JsonElement body)
        => body.TryGetProperty("password", out var password)
            ? password.GetString()!
            : body.GetProperty("nested")[0].GetProperty("password").GetString()!;
}
