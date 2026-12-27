using System.Collections.Concurrent;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NGB.Hosting.AspNetCore;
using NGB.Hosting.AspNetCore.Health;
using NGB.OpenTelemetry.Http;
using NGB.Tools.Diagnostics;
using OpenTelemetry.Exporter;
using Serilog.AspNetCore;
using Serilog.Events;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class ProbeMetricsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Probes_have_a_separate_metric_dimension_even_without_traces(bool tracing)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var traces = new ConcurrentQueue<byte[]>();
        var metrics = new ConcurrentQueue<byte[]>();
        var collector = WebApplication.CreateSlimBuilder();
        collector.Logging.ClearProviders();
        collector.WebHost.UseUrls("http://127.0.0.1:0");
        await using var receiver = collector.Build();
        const string discovery = "/.well-known/openid-configuration";
        receiver.MapGet("/", () => Results.NoContent());
        receiver.MapGet(discovery, () => Results.StatusCode(502));
        receiver.MapPost("/internal", () => Results.NoContent());
        receiver.MapPost("/v1/{signal}", async (HttpContext context, string signal) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, ct);
            (signal == "traces" ? traces : metrics).Enqueue(buffer.ToArray());
            context.Response.ContentType = "application/x-protobuf";
        });
        await receiver.StartAsync(ct);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["Observability:Enabled"] = "true";
        builder.Configuration["Observability:Http:CaptureQueryString"] = "true";
        builder.Configuration["Observability:Tracing:Enabled"] = tracing.ToString();
        builder.Configuration["Observability:Otlp:Endpoint"] = receiver.Urls.Single();
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
        builder.Services.AddHttpClient();
        await using (var app = builder.Build())
        {
            app.MapGet("/health", (HttpContext context) =>
                context.Request.Query.ContainsKey("failed") ? Results.StatusCode(503) : Results.Ok());
            app.MapGet("/health-report", () => Results.Ok());
            await app.StartAsync(ct);
            var factory = app.Services.GetRequiredService<IHttpClientFactory>();
            using var client = factory.CreateClient();
            client.BaseAddress = new Uri(app.Urls.Single());
            using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
            using var healthy = client.Send(request, ct);
            healthy.StatusCode.Should().Be(HttpStatusCode.OK);
            using var failed = await client.GetAsync("/health?failed=1", ct);
            failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            using var report = await client.GetAsync("/health-report", ct);
            report.StatusCode.Should().Be(HttpStatusCode.OK);
            var address = receiver.Urls.Single();
            var web = new ExternalCheck(factory, address + "/", null);
            var keycloak = new ExternalCheck(factory, address + discovery + "?hint=canary", "Keycloak");
            (await web.CheckHealthAsync(new HealthCheckContext(), ct)).Status.Should().Be(HealthStatus.Healthy);
            (await keycloak.CheckHealthAsync(new HealthCheckContext(), ct)).Status.Should().Be(HealthStatus.Unhealthy);
            using var ordinary = new HttpRequestMessage(HttpMethod.Get, address + "/");
            ordinary.Options.Set(DiagnosticHealthProbe.RequestKey, false);
            using var normal = await client.SendAsync(ordinary, ct);
            normal.StatusCode.Should().Be(HttpStatusCode.NoContent);

            var exporter = new OtlpExporterOptions();
            ObservabilityOptions.Read(builder.Configuration, "test")!.ConfigureMetrics(exporter);
            using var transport = exporter.HttpClientFactory();
            using var delivery = await transport.PostAsync(receiver.Urls.Single() + "/internal", null, ct);
            delivery.StatusCode.Should().Be(HttpStatusCode.NoContent);
            await app.StopAsync(ct);
        }

        await receiver.StopAsync(ct);
        foreach (var name in new[] { "http.server.request.duration", "http.client.request.duration" })
        {
            var points = Signals(metrics).Where(metric => metric.Text(1) == name)
                .SelectMany(metric => metric.Children(9)).SelectMany(histogram => histogram.Children(1)).ToArray();
            var marked = points.Where(point => point.Children(9).Any(tag => tag.Text(1) == "ngb.probe")).ToArray();
            marked.Should().HaveCount(name == "http.client.request.duration" ? 4 : 2);
            points.Except(marked).Should().Contain(point =>
                point.Children(9).Any(tag => tag.Text(1) == "http.response.status_code"));
            if (name == "http.client.request.duration")
                points.Should().OnlyContain(point => point.Attribute(9, "http.request.method") == "GET");
        }

        var paths = Signals(traces).Where(span => span.Children(9).Any(tag => tag.Text(1) == "url.path"))
            .Select(span => span.Attribute(9, "url.path")).ToArray();
        paths.Count(path => path == "/").Should().Be(tracing ? 1 : 0);
        paths.Count(path => path == discovery).Should().Be(tracing ? 1 : 0);
        foreach (var payload in traces)
            System.Text.Encoding.UTF8.GetString(payload).Should().NotContain("canary");

        var spans = Signals(traces).Where(span => span.Children(9).Any(tag => tag.Text(1) == "url.path"))
            .Where(span => span.Attribute(9, "url.path") == "/health").ToArray();
        spans.Should().HaveCount(tracing ? 2 : 0);
        foreach (var span in spans)
        {
            var status = span.Children(9).Single(tag => tag.Text(1) == "http.response.status_code");
            status.Children(2).Single().UInt64(3).Should().Be(503);
        }
    }

    [Fact]
    public async Task Middleware_works_without_http_measurement_features()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var builder = new ApplicationBuilder(services);
        var filter = new ProbeMetrics();
        filter.Configure((IApplicationBuilder app) => app.Run(_ => Task.CompletedTask))(builder);
        var pipeline = builder.Build();
        var context = new DefaultHttpContext();
        context.Request.Path = "/health";
        await pipeline(context);
        context.Request.Path = default;
        await pipeline(context);
    }

    [Theory]
    [InlineData("/health", 200, 999, false, LogEventLevel.Debug)]
    [InlineData("/HEALTH/", 299, 1000, false, LogEventLevel.Warning)]
    [InlineData("/health", 199, 1, false, LogEventLevel.Error)]
    [InlineData("/health", 300, 1001, false, LogEventLevel.Error)]
    [InlineData("/health", 200, 2, true, LogEventLevel.Error)]
    [InlineData("/health-report", 200, 1001, false, LogEventLevel.Information)]
    public async Task Serilog_distinguishes_routine_slow_and_failed_checks(
        string path, int status, double elapsed, bool throws, LogEventLevel level)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Host.AddSerilog();
        await using var app = builder.Build();
        var logging = app.Services.GetRequiredService<IOptions<RequestLoggingOptions>>().Value;
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Response.StatusCode = status;
        logging.GetLevel(context, elapsed, throws ? new IOException() : null).Should().Be(level);
    }

    private sealed class ExternalCheck(IHttpClientFactory factory, string url, string? client)
        : BaseHttpExternalHealthCheck(factory, url, "Test", client);

    private static IEnumerable<OtlpMessage> Signals(IEnumerable<byte[]> requests)
        => requests.SelectMany(bytes => new OtlpMessage(bytes).Children(1))
            .SelectMany(resource => resource.Children(2))
            .SelectMany(scope => scope.Children(2));
}
