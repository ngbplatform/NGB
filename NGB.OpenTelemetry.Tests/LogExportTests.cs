using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NGB.Hosting.AspNetCore;
using NGB.Tools.Exceptions;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class LogExportTests
{
    [Theory]
    [InlineData("unknown")]
    [InlineData("None")]
    [InlineData("1")]
    [InlineData("Information,Error")]
    public void Only_named_enabled_levels_are_accepted_when_logs_are_enabled(string value)
    {
        var configuration = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["Observability:Logs:MinimumLevel"] = value
        };

        ObservabilityOptions.Read(configuration, "api")!.LogsMinimumLevel.Should().BeNull();
        configuration["Observability:Logs:Enabled"] = "true";
        var read = () => ObservabilityOptions.Read(configuration, "api");
        read.Should().Throw<NgbConfigurationViolationException>().WithMessage("*Logs:MinimumLevel*");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Only_projected_logs_reach_otlp_and_Seq_remains_independent(bool grpc, bool reject)
    {
        var requests = new ConcurrentQueue<byte[]>();
        var seq = new ConcurrentQueue<string>();
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
            listen.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));
        await using var receiver = server.Build();
        var path = grpc ? "/opentelemetry.proto.collector.logs.v1.LogsService/Export" : "/prefix/v1/logs";
        receiver.MapPost(path, async (HttpContext context) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
            if (context.Request.Headers["x-test"] == "transport-canary")
                requests.Enqueue(buffer.ToArray());

            if (grpc)
            {
                context.Response.ContentType = "application/grpc";
                context.Response.DeclareTrailer("grpc-status");
                await context.Response.Body.WriteAsync(new byte[5], context.RequestAborted);
                context.Response.AppendTrailer("grpc-status", "0");
            }
            else
            {
                context.Response.ContentType = "application/x-protobuf";
                context.Response.StatusCode = reject ? 503 : 200;
            }
        });
        receiver.MapPost("/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            seq.Enqueue(await reader.ReadToEndAsync(context.RequestAborted));
            await context.Response.WriteAsJsonAsync(new { }, context.RequestAborted);
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await receiver.StartAsync(timeout.Token);
        var builder = WebApplication.CreateBuilder();
        var settings = builder.Configuration;
        settings["Observability:Enabled"] = "true";
        settings["Observability:Metrics:Enabled"] = "false";
        settings["Observability:Tracing:Enabled"] = "false";
        settings["Observability:Logs:Enabled"] = "true";
        settings["Observability:Otlp:Endpoint"] = receiver.Urls.Single() + (grpc ? "" : "/prefix");
        settings["Observability:Otlp:Protocol"] = grpc ? "Grpc" : "HttpProtobuf";
        settings["OTEL_EXPORTER_OTLP_HEADERS"] = "x-test=transport-canary";
        settings["OTEL_SERVICE_NAME"] = "log-test";
        settings["Serilog:Enrich:0"] = "FromLogContext";
        if (!grpc)
        {
            settings["Observability:Logs:MinimumLevel"] = "warning";
            settings["Serilog:Using:0"] = "Serilog.Sinks.Seq";
            settings["Serilog:WriteTo:0:Name"] = "Seq";
            settings["Serilog:WriteTo:0:Args:serverUrl"] = receiver.Urls.Single();
        }

        builder.Host.AddSerilog();
        builder.Services.AddNgbOpenTelemetry(settings, builder.Environment);
        builder.Services.AddNgbOpenTelemetry(settings, builder.Environment);
        using var activity = new Activity("request").Start();
        var documentId = Guid.NewGuid();
        await using (var app = builder.Build())
        {
            app.Services.GetService<TracerProvider>().Should().BeNull();
            var logger = app.Services.GetRequiredService<ILogger<LogExportTests>>();
            using var scope = logger.BeginScope(new Dictionary<string, object>
            {
                ["Application"] = "canary",
                ["Query"] = "canary",
                ["DocumentId"] = documentId
            });
            if (!grpc)
                logger.LogInformation("canary");

            logger.LogError(new InvalidOperationException("canary"), "canary {Password}", "canary");
        }

        await receiver.StopAsync(timeout.Token);
        var payload = requests.Should().ContainSingle().Which;
        Encoding.UTF8.GetString(payload).Should().NotContain("canary");
        var request = new OtlpMessage(grpc ? payload.AsSpan(5) : payload);
        var resourceLogs = request.Children(1).Should().ContainSingle().Which;
        var resource = resourceLogs.Children(1).Should().ContainSingle().Which;
        resource.Attribute(1, "service.name").Should().Be("log-test");
        resource.Attribute(1, "deployment.environment.name").Should().Be(builder.Environment.EnvironmentName);
        var entry = resourceLogs.Children(2).SelectMany(scope => scope.Children(2)).Should().ContainSingle().Which;
        entry.Attribute(6, "Application").Should().Be(builder.Environment.ApplicationName);
        entry.Attribute(6, "ExceptionType").Should().Be(nameof(InvalidOperationException));
        entry.Attribute(6, "DocumentId").Should().Be(documentId.ToString());
        entry.Children(5).Single().Text(1).Should().Contain(nameof(InvalidOperationException));
        entry.Value(9).Should().Equal(Convert.FromHexString(activity.TraceId.ToString()));
        entry.Value(10).Should().Equal(Convert.FromHexString(activity.SpanId.ToString()));
        if (!grpc)
        {
            var events = string.Join("", seq);
            events.Should().Contain(activity.TraceId.ToString()).And.Contain(builder.Environment.ApplicationName)
                .And.Contain("Diagnostic event").And.Contain(nameof(InvalidOperationException)).And.NotContain("canary");
        }
    }
}
