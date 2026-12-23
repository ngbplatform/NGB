using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NGB.Hosting.AspNetCore;
using NGB.Tools.Diagnostics;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class TransportFailureTests
{
    [Theory]
    [InlineData(429, false, false)]
    [InlineData(503, false, false)]
    [InlineData(503, false, true)]
    [InlineData(8, true, false)]
    [InlineData(14, true, false)]
    [InlineData(14, true, true)]
    public async Task UnavailableCollectorDoesNotChangeTheResultAndRecovers(int failure, bool grpc, bool metrics)
    {
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, endpoint =>
            endpoint.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));
        await using var collector = server.Build();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var path = grpc ? "/opentelemetry.proto.collector.trace.v1.TraceService/Export" : "/v1/traces";
        collector.MapPost(path, async (HttpContext context) =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            var unavailable = first.TrySetResult();
            if (unavailable)
                await release.Task.WaitAsync(context.RequestAborted);

            if (grpc)
            {
                context.Response.ContentType = "application/grpc";
                context.Response.DeclareTrailer("grpc-status");
                await context.Response.Body.WriteAsync(new byte[5], context.RequestAborted);
                context.Response.AppendTrailer("grpc-status", unavailable ? failure.ToString() : "0");
            }
            else
            {
                context.Response.ContentType = "application/x-protobuf";
                context.Response.StatusCode = unavailable ? failure : 200;
            }

            if (!unavailable)
                recovered.TrySetResult();
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await collector.StartAsync(timeout.Token);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["Observability:Enabled"] = "true";
        builder.Configuration["Observability:Metrics:Enabled"] = metrics.ToString();
        builder.Configuration["Observability:Otlp:Protocol"] = grpc ? "Grpc" : "HttpProtobuf";
        builder.Configuration["Observability:Otlp:Endpoint"] = collector.Urls.Single();
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
        using var host = builder.Build();
        await host.StartAsync(timeout.Token);
        var provider = host.Services.GetRequiredService<TracerProvider>();
        using var diagnostics = new NgbDiagnostics(["demo.execute"], []);
        var results = new List<int>();

        async Task ExecuteAsync(int value)
        {
            await diagnostics.ExecuteAsync("demo.execute", (_, _) =>
            {
                results.Add(value);
                return Task.CompletedTask;
            }, timeout.Token);
        }

        await ExecuteAsync(1);
        var flush = Task.Run(() => provider.ForceFlush(8000), timeout.Token);
        try
        {
            await first.Task.WaitAsync(timeout.Token);
            await ExecuteAsync(2).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal([1, 2], results);
        }
        finally
        {
            release.TrySetResult();
        }

        await flush.WaitAsync(timeout.Token);
        await ExecuteAsync(3);
        provider.ForceFlush(5000);
        await recovered.Task.WaitAsync(timeout.Token);
        var signal = host.Services.GetServices<IHostedService>().OfType<ExportMonitor>()
            .Single().Signals.Single(item => item.Name == "traces");
        signal.Failures.Should().BePositive();
        signal.LastSuccess.Should().BePositive();
        Assert.Equal([1, 2, 3], results);
        await host.StopAsync(timeout.Token);
        await collector.StopAsync(timeout.Token);
    }

    [Theory]
    [InlineData("http://127.0.0.1:1")]
    [InlineData("http://collector.invalid:4318")]
    public async Task Refused_or_unresolvable_receivers_do_not_fail_application_work(string endpoint)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["Observability:Enabled"] = "true";
        builder.Configuration["Observability:Otlp:Endpoint"] = endpoint;
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var host = builder.Build();
        await host.StartAsync(timeout.Token);
        using var diagnostics = new NgbDiagnostics(["demo.execute"], []);
        var completed = 0;
        await diagnostics.ExecuteAsync("demo.execute", (_, _) =>
        {
            completed++;
            return Task.CompletedTask;
        }, timeout.Token);
        Assert.Equal(1, completed);
        var provider = host.Services.GetRequiredService<TracerProvider>();
        Assert.True(provider.ForceFlush(8000));
        await host.StopAsync(timeout.Token);
        Assert.Equal(1, completed);
    }

    [Fact]
    public async Task Queue_saturation_drops_telemetry_without_blocking_the_producer_or_shutdown()
    {
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var collector = server.Build();
        var exporting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = 0;
        collector.MapPost("/v1/traces", async (HttpContext context) =>
        {
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
            var packet = new OtlpMessage(buffer.ToArray());
            var count = packet.Children(1).SelectMany(resource => resource.Children(2))
                .SelectMany(scope => scope.Children(2)).Count(span => span.Text(5) == "application.operation");
            Interlocked.Add(ref received, count);
            exporting.TrySetResult();
            await release.Task.WaitAsync(context.RequestAborted);
            context.Response.ContentType = "application/x-protobuf";
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await collector.StartAsync(timeout.Token);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["Observability:Enabled"] = "true";
        builder.Configuration["Observability:Metrics:Enabled"] = "false";
        builder.Configuration["Observability:Otlp:Endpoint"] = collector.Urls.Single();
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
        using var host = builder.Build();
        await host.StartAsync(timeout.Token);
        using var diagnostics = new NgbDiagnostics(["demo.execute"], []);
        var provider = host.Services.GetRequiredService<TracerProvider>();
        using (var first = diagnostics.StartOperation("demo.execute"))
            first.Complete();

        var flush = Task.Run(() => provider.ForceFlush(8000), timeout.Token);
        await exporting.Task.WaitAsync(timeout.Token);
        const int attempts = 10000;
        var completed = 0;
        try
        {
            await Task.Run(() =>
            {
                for (var index = 0; index < attempts; index++)
                {
                    using var operation = diagnostics.StartOperation("demo.execute");
                    completed++;
                    operation.Complete();
                }
            }, timeout.Token).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(attempts, completed);
            Assert.Equal(1, Volatile.Read(ref received));
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await flush.WaitAsync(timeout.Token));
        Assert.True(provider.Shutdown(8000));
        Assert.InRange(received, 2, attempts - 1);
        var signal = host.Services.GetServices<IHostedService>().OfType<ExportMonitor>().Single().Signals.Single();
        signal.Dropped.Should().Be(attempts + 1 - received);
        await host.StopAsync(timeout.Token);
        await collector.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task ConfiguredSeqSinkReceivesSafeEventsWithNativeTraceContextWhenOtlpIsOff()
    {
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var receiver = server.Build();
        var bodies = new ConcurrentQueue<string>();
        receiver.MapPost("/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            bodies.Enqueue(await reader.ReadToEndAsync(context.RequestAborted));
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{}");
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await receiver.StartAsync(timeout.Token);

        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Observability:Enabled"] = "false";
        builder.Configuration["Serilog:Using:0"] = "Serilog.Sinks.Seq";
        builder.Configuration["Serilog:WriteTo:0:Name"] = "Seq";
        builder.Configuration["Serilog:WriteTo:0:Args:serverUrl"] = receiver.Urls.Single();
        builder.Configuration["Serilog:Enrich:0"] = "FromLogContext";
        builder.Host.AddSerilog();
        builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
        var id = Guid.NewGuid();
        using var activity = new Activity("test").Start();
        await using (var application = builder.Build())
        {
            Assert.Null(application.Services.GetService<TracerProvider>());
            var logger = application.Services.GetRequiredService<ILogger<TransportFailureTests>>();
            using var scope = logger.BeginScope(new Dictionary<string, object>
            {
                ["DocumentId"] = id,
                ["EventCode"] = "canary",
                ["Query"] = "access_token=canary"
            });
            logger.LogError(
                new InvalidOperationException("canary", new Exception("canary")),
                "canary {File} {@Payload}", "canary", new { Body = "canary" });
            logger.LogWarning(DiagnosticEvents.SnapshotFailure, nameof(TimeoutException));
            logger.LogWarning(DiagnosticEvents.ExpirationFailure, nameof(IOException));
            logger.LogError(DiagnosticEvents.JobLockLost, "platform.schema.validate");
            logger.LogError(new InvalidOperationException("canary"), DiagnosticEvents.JobNotificationFailure,
                "platform.schema.validate", id, "Failed");
            logger.LogWarning(DiagnosticEvents.OutboxFailure, nameof(ArgumentException), id, 1);
        }

        await receiver.StopAsync(timeout.Token);
        var payload = string.Join("\n", bodies);
        Assert.DoesNotContain("canary", payload);
        Assert.Contains(id.ToString("D"), payload);
        Assert.Contains(activity.TraceId.ToHexString(), payload);
        Assert.Contains(activity.SpanId.ToHexString(), payload);
        Assert.Contains("InvalidOperationException", payload);
        Assert.Contains("TimeoutException", payload);
        Assert.Contains("IOException", payload);
        Assert.Contains("\"EventCode\":\"work_center.snapshot.failed\"", payload);
        Assert.Contains("\"EventCode\":\"attachments.expiration.failed\"", payload);
        Assert.Contains("\"EventCode\":\"job.execution_lock_lost\"", payload);
        Assert.Contains("\"EventCode\":\"job.notification.failed\"", payload);
        Assert.Contains("\"EventCode\":\"outbox.delivery.failed\"", payload);
    }
}
