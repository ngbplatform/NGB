using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class ExportTests
{
    [Theory]
    [InlineData("Observability:Enabled", "invalid")]
    [InlineData("Observability:Logs:Enabled", "invalid")]
    [InlineData("Observability:Otlp:Endpoint", "http://localhost/v1/logs")]
    [InlineData("Observability:Tracing:SamplingRatio", "-1")]
    [InlineData("Observability:Tracing:SamplingRatio", "NaN")]
    [InlineData("Observability:Tracing:SamplingRatio", "1.01")]
    [InlineData("Observability:Tracing:SamplingRatio", "0,25")]
    [InlineData("Observability:Otlp:Endpoint", "http://user:private@localhost")]
    [InlineData("Observability:Otlp:Endpoint", "http://localhost:4317")]
    [InlineData("Observability:Otlp:Endpoint", "http://localhost/v1/metrics")]
    [InlineData("Observability:Otlp:Protocol", "unknown")]
    [InlineData("OTEL_EXPORTER_OTLP_PROTOCOL", "unknown")]
    [InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "file:///private")]
    [InlineData("OTEL_EXPORTER_OTLP_HEADERS", "key=private\n")]
    [InlineData("OTEL_EXPORTER_OTLP_HEADERS", "invalid")]
    [InlineData("OTEL_EXPORTER_OTLP_HEADERS", "invalid field=secret")]
    [InlineData("OTEL_EXPORTER_OTLP_HEADERS", "field=")]
    [InlineData("OTEL_SERVICE_NAME", "canary@example.com")]
    public void InvalidConfigurationReportsOnlyKey(string key, string value)
    {
        var configuration = new ConfigurationManager { ["Observability:Enabled"] = "true" };
        configuration[key] = value;

        var error = Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, "test"));
        Assert.Contains(key, error.Message);
        Assert.DoesNotContain(value, error.Message);
    }

    [Fact]
    public void MasterSwitchPrecedesValidationAndDefaults()
    {
        var configuration = new ConfigurationManager { ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "invalid" };
        Assert.Null(ObservabilityOptions.Read(configuration, "test"));
        configuration["Observability:Enabled"] = "false";
        Assert.Null(ObservabilityOptions.Read(configuration, "test"));

        configuration["Observability:Enabled"] = "true";
        configuration["Observability:Tracing:Enabled"] = "false";
        configuration["Observability:Metrics:Enabled"] = "false";
        Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, "test"));

        configuration["Observability:Metrics:Enabled"] = "true";
        configuration["Observability:Tracing:SamplingRatio"] = "invalid";
        configuration["OTEL_EXPORTER_OTLP_PROTOCOL"] = "grpc";
        configuration["OTEL_RESOURCE_ATTRIBUTES"] = "service.name=demo";
        var options = Assert.IsType<ObservabilityOptions>(ObservabilityOptions.Read(configuration, "test"));
        Assert.Equal("demo", options.ServiceName);
        Assert.Equal(4317, options.Endpoint.Port);
        Assert.False(options.Tracing);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task HostExportsOnlySelectedSignals(bool grpc, bool metrics, bool tracing)
    {
        var requests = new ConcurrentQueue<Request>();
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
            listen.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));

        await using var collector = server.Build();
        collector.MapPost("/{**path}", async (HttpContext context) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer);
            requests.Enqueue(new Request(
                context.Request.Path.Value!,
                context.Request.Headers["x-test"].ToString(),
                buffer.ToArray()));

            if (grpc)
            {
                context.Response.ContentType = "application/grpc";
                context.Response.DeclareTrailer("grpc-status");
                await context.Response.Body.WriteAsync(new byte[5]);
                context.Response.AppendTrailer("grpc-status", "0");
            }
            else
            {
                context.Response.ContentType = "application/x-protobuf";
            }
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await collector.StartAsync(timeout.Token);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["Observability:Enabled"] = "true";
        builder.Configuration["Observability:Metrics:Enabled"] = metrics.ToString();
        builder.Configuration["Observability:Tracing:Enabled"] = tracing.ToString();
        builder.Configuration["Observability:Otlp:Endpoint"] = "http://invalid.invalid";
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = collector.Urls.Single() + (grpc ? "" : "/collector/");
        builder.Configuration["OTEL_EXPORTER_OTLP_PROTOCOL"] = grpc ? "grpc" : "http/protobuf";
        builder.Configuration["OTEL_EXPORTER_OTLP_HEADERS"] = "x-test=transport-canary";
        builder.Configuration["OTEL_RESOURCE_ATTRIBUTES"] = "service.name=canary,other=canary";
        builder.Configuration["OTEL_SERVICE_NAME"] = "test-api";
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

        using var host = builder.Build();
        await host.StartAsync(timeout.Token);
        using var diagnostics = new NgbDiagnostics(["test.execute"], ["test.stage"]);
        using var database = new ActivitySource("Npgsql");
        using var dbMeter = new Meter("Npgsql");
        var commands = dbMeter.CreateCounter<long>("test.commands");
        using var serverMeter = new Meter("Microsoft.AspNetCore.Hosting");
        var routes = serverMeter.CreateCounter<long>("test.routes");
        for (var index = 0; index < 2000; index++)
        {
            routes.Add(1,
                new KeyValuePair<string, object?>("http.route", $"/registered/{index}"),
                new KeyValuePair<string, object?>("url.path", $"/canary/{Guid.NewGuid():N}"));
        }
        using var legacy = new Meter("NGB.Platform");
        var milliseconds = legacy.CreateHistogram<double>("ngb.document_action.duration", "ms");
        var attempts = legacy.CreateCounter<long>("ngb.document_action.executions");
        attempts.Add(1);
        milliseconds.Record(200);

        var columns = Enumerable.Range(1, 1500).Select(i => $"d.amount_{i}");
        var query = $"select {string.Join(", ", columns)} from documents d /* отчёт */\n" +
                    "where d.id = @document_id and d.status = 'Posted';";
        await diagnostics.ExecuteAsync("test.execute", (operation, _) =>
        {
            using var stage = operation.StartStage("test.stage");
            using var activity = database.StartActivity("command", ActivityKind.Client);
            Assert.Equal(tracing, activity is not null);
            activity?.SetTag("db.query.text", query);
            activity?.SetTag("db.query.parameter.document_id", "canary-named");
            activity?.SetTag("db.query.parameter.1", "canary-positional");
            activity?.SetTag("db.statement", "canary-legacy");
            activity?.AddEvent(new ActivityEvent("received-first-response"));
            activity?.SetTag("db.connection.string", "canary");
            activity?.SetStatus(ActivityStatusCode.Error, "canary");
            activity?.AddException(new InvalidOperationException("canary"));
            commands.Add(2, new KeyValuePair<string, object?>("db.client.connection.pool.name", "canary"));
            return Task.CompletedTask;
        }, timeout.Token);

        using (var poll = database.StartActivity("command", ActivityKind.Client))
        {
            poll?.SetTag("db.query.text", "SELECT * FROM ignored_fast_root");
            poll?.AddEvent(new ActivityEvent("received-first-response"));
            poll?.SetEndTime(poll.StartTimeUtc.AddMilliseconds(1));
        }

        using (var operation = NgbTrace.Start("test.projection"))
        {
            if (operation is not null)
            {
                operation.DisplayName = "canary-display";
                operation.SetTag("ai.input", "canary-input");
                operation.SetTag("tool.output", "canary-output");
                operation.SetTag("document.id", "canary-document");
                operation.SetTag("stage.code", "canary?secret");
                operation.SetTag("outcome", "success");
            }
        }

        using (var parent = new Activity("upstream").Start())
        {
            parent.ActivityTraceFlags = ActivityTraceFlags.Recorded;
            parent.TraceStateString = "vendor=canary-parent";
            using (NgbTrace.Start("test.child"))
            using (NgbTrace.Start("test.grandchild"))
            {
                using var duplicate = NgbTrace.Start("test.duplicate");
                duplicate?.AddTag("outcome", "success");
                duplicate?.AddTag("outcome", "canary?private");
                using var unsafeRoute = new ActivitySource("Microsoft.AspNetCore");
                using var request = unsafeRoute.StartActivity("test.route", ActivityKind.Server);
                request?.AddTag("http.route", "/registered");
                request?.AddTag("http.route", "/canary?secret");
            }

            Assert.Equal("vendor=canary-parent", parent.TraceStateString);
        }

        using (var unsafeEvent = NgbTrace.Start("test.unsafe_event"))
            unsafeEvent?.AddEvent(new ActivityEvent("canary-event"));

        using (var unsafeLink = NgbTrace.Start("test.unsafe_link"))
        {
            var context = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);
            unsafeLink?.AddLink(new ActivityLink(context, new ActivityTagsCollection { ["payload"] = "canary-link" }));
        }

        using (NgbTrace.Measure("test.measure"))
        {
            using var producer = NgbTrace.Start("outbox.publish", ActivityKind.Producer);
            var parent = NgbTrace.Capture(producer, NgbTrace.HasListeners);
            using var delivery = NgbTrace.StartConsumer("work_center.outbox.project", parent);
            Assert.Equal(tracing, delivery.Span?.Links.Any() == true);
        }

        var traces = host.Services.GetService<TracerProvider>();
        var meters = host.Services.GetService<MeterProvider>();
        Assert.Equal(tracing, traces is not null);
        Assert.Equal(metrics, meters is not null);
        Assert.True(traces?.ForceFlush(5000) ?? true);
        Assert.True(meters?.ForceFlush(5000) ?? true);

        Assert.Equal((metrics ? 1 : 0) + (tracing ? 1 : 0), requests.Count);
        foreach (var request in requests)
        {
            Assert.Equal("transport-canary", request.Header);
            if (grpc)
            {
                Assert.Equal(0, request.Payload[0]);
                Assert.Equal(request.Payload.Length - 5, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(request.Payload.AsSpan(1)));
            }

            var message = new OtlpMessage(request.Payload.AsSpan(grpc ? 5 : 0));
            var resource = Assert.Single(message.Children(1));
            var attributes = Assert.Single(resource.Children(1));
            Assert.Equal("test-api", attributes.Attribute(1, "service.name"));
            Assert.Equal("NGB", attributes.Attribute(1, "service.namespace"));
            Assert.Equal(NgbTrace.Version, attributes.Attribute(1, "ngb.platform.version"));
            Assert.True(Guid.TryParse(attributes.Attribute(1, "service.instance.id"), out _));
            var signals = resource.Children(2).SelectMany(scope => scope.Children(2)).ToArray();

            var payload = Encoding.UTF8.GetString(request.Payload);
            Assert.Contains("test-api", payload);
            Assert.Contains("ngb.platform.version", payload);
            Assert.DoesNotContain("canary", payload, StringComparison.OrdinalIgnoreCase);

            if (request.Path.Contains("trace", StringComparison.Ordinal))
            {
                Assert.True(tracing);
                Assert.Equal(grpc ? "/opentelemetry.proto.collector.trace.v1.TraceService/Export" : "/collector/v1/traces", request.Path);
                var producer = Assert.Single(signals, span => span.Text(5) == "outbox.publish");
                var consumer = Assert.Single(signals, span => span.Text(5) == "work_center.outbox.project");
                var link = Assert.Single(consumer.Children(13));
                Assert.NotEqual(producer.Value(1), consumer.Value(1));
                Assert.Equal(producer.Value(1), link.Value(1));
                Assert.Equal(producer.Value(2), link.Value(2));
                Assert.Equal(16, consumer.Value(1).Length);
                Assert.Equal(8, consumer.Value(2).Length);
                var projected = Assert.Single(signals, span => span.Text(5) == "test.projection");
                Assert.Equal("success", projected.Attribute(9, "outcome"));
                Assert.Single(signals, span => span.Text(5) == "test.child");
                Assert.Single(signals, span => span.Text(5) == "test.grandchild");
                Assert.DoesNotContain("test.duplicate", payload);
                Assert.DoesNotContain("HTTP /registered", payload);
                Assert.DoesNotContain("test.unsafe_event", payload);
                Assert.DoesNotContain("test.unsafe_link", payload);
                Assert.Contains("application.stage", payload);

                var querySpan = Assert.Single(signals, span => span.Text(5) == "postgresql SELECT");
                Assert.Equal(query, querySpan.Attribute(9, "db.query.text"));
                Assert.Equal(SqlQueryFingerprint.Create(query), querySpan.Attribute(9, "ngb.sql.fingerprint"));
                Assert.Single(querySpan.Children(11), item => item.Text(2) == "received-first-response");
                Assert.DoesNotContain("db.query.parameter", payload);
                Assert.DoesNotContain("ignored_fast_root", payload);
            }
            else
            {
                Assert.True(metrics);
                Assert.Equal(grpc ? "/opentelemetry.proto.collector.metrics.v1.MetricsService/Export" : "/collector/v1/metrics", request.Path);
                var routeMetric = Assert.Single(signals, item => item.Text(1) == "test.routes");
                var points = Assert.Single(routeMetric.Children(7)).Children(1).ToArray();
                // The SDK keeps one overflow series in addition to the configured 512 streams.
                Assert.Equal(513, points.Length);
                Assert.Equal(2000, points.Sum(point => (long)point.UInt64(6)));
                Assert.Single(points, point => point.Children(7).Any(tag => tag.Text(1) == "otel.metric.overflow"));

                var metric = Assert.Single(signals, item => item.Text(1) == "ngb.application.operation.duration");
                Assert.Equal("s", metric.Text(3));
                var point = Assert.Single(Assert.Single(metric.Children(9)).Children(1));
                Assert.Equal(1UL, point.UInt64(4));
                Assert.Equal("test.execute", point.Attribute(9, "operation.code"));
                Assert.Equal("success", point.Attribute(9, "outcome"));
                Assert.DoesNotContain("db.query.text", payload);
                Assert.DoesNotContain(query, payload);

                var counter = Assert.Single(signals, item => item.Text(1) == "test.commands");
                var sum = Assert.Single(Assert.Single(counter.Children(7)).Children(1));
                Assert.Equal(2UL, sum.UInt64(6));
                Assert.Contains("ngb.application.operation.duration", payload);
                Assert.Contains("test.commands", payload);
                Assert.Contains(signals, metric => metric.Text(1) == "ngb.document_action.duration" && metric.Text(3) == "ms");
                Assert.Contains(signals, metric => metric.Text(1) == "ngb.document_action.executions");
            }
        }

        await host.StopAsync(timeout.Token);
        await collector.StopAsync(timeout.Token);
    }

    private sealed record Request(string Path, string Header, byte[] Payload);
}
