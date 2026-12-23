using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NGB.OpenTelemetry.Http;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class OtlpAcknowledgementTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Partial_success_counts_only_rejected_records_without_retrying_the_batch(bool grpc)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var server = WebApplication.CreateSlimBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, endpoint =>
            endpoint.Protocols = grpc ? HttpProtocols.Http2 : HttpProtocols.Http1));
        await using var collector = server.Build();
        var requests = 0;
        collector.MapPost("/{**path}", async (HttpContext context) =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            var rejected = Interlocked.Increment(ref requests) == 1 ? (byte)1 : (byte)0;
            if (grpc)
            {
                context.Response.ContentType = "application/grpc";
                context.Response.DeclareTrailer("grpc-status");
                await context.Response.Body.WriteAsync(new byte[] { 0, 0, 0, 0, 12 }, context.RequestAborted);
            }
            else
            {
                context.Response.ContentType = "application/x-protobuf";
            }

            byte[] message = [10, 10, 8, rejected, 18, 6, .. "canary"u8];
            await context.Response.Body.WriteAsync(message, context.RequestAborted);
            if (grpc)
                context.Response.AppendTrailer("grpc-status", "0");
        });
        await collector.StartAsync(timeout.Token);

        var settings = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["Observability:Metrics:Enabled"] = "false",
            ["Observability:Otlp:Endpoint"] = collector.Urls.Single(),
            ["Observability:Otlp:Protocol"] = grpc ? "Grpc" : "HttpProtobuf"
        };
        var options = ObservabilityOptions.Read(settings, "test")!;
        using var monitor = new ExportMonitor(options);
        using var source = new System.Diagnostics.ActivitySource("PartialSuccess");
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name)
            .AddOtlpExporter(options.ConfigureTraces).Build()!;
        for (var batch = 0; batch < 2; batch++)
        {
            source.StartActivity("first")!.Stop();
            source.StartActivity("second")!.Stop();
            provider.ForceFlush(5000).Should().BeTrue();
            options.TraceDelivery.Rejected.Should().Be(1);
        }

        requests.Should().Be(2);
        options.TraceDelivery.Failures.Should().Be(0);
        using var writer = new StringWriter();
        monitor.Report(writer);
        writer.ToString().Should().Contain("[traces]").And.Contain("rejected=1").And.NotContain("canary");
        await collector.StopAsync(timeout.Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Certificate_transport_keeps_request_headers_payload_and_response_limits(bool oversized)
    {
        var settings = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE"] = "test.pem",
            ["Observability:Otlp:Protocol"] = "Grpc"
        };
        var options = ObservabilityOptions.Read(settings, "test")!;
        using var sdk = new HttpClient(new CertificateHandler(oversized));
        var exporter = new OtlpExporterOptions { HttpClientFactory = () => sdk, MaxResponseSizeBytes = 1024 };
        options.ConfigureMetrics(exporter);
        using var client = exporter.HttpClientFactory();
        using var request = new HttpRequestMessage(HttpMethod.Post, options.MetricDelivery.Endpoint)
        {
            Version = HttpVersion.Version20,
            Content = new StringContent("payload")
        };
        request.Headers.Add("x-test", "verified");
        if (oversized)
        {
            var send = () => client.SendAsync(request);
            await send.Should().ThrowAsync<HttpRequestException>();
            options.MetricDelivery.Rejected.Should().Be(0);
        }
        else
        {
            using var response = await client.SendAsync(request);
            (await response.Content.ReadAsByteArrayAsync()).Should().Equal(CertificateHandler.Response);
            options.MetricDelivery.Rejected.Should().Be(150);
        }

        (await request.Content.ReadAsStringAsync()).Should().Be("payload");
    }

    [Fact]
    public void Unknown_fields_and_warning_text_are_skipped()
    {
        byte[] response = [17, 0, 0, 0, 0, 0, 0, 0, 0, 29, 0, 0, 0, 0, 10, 6, 18, 2, 8, 7, 8, 4];
        OtlpAcknowledgement.Rejected(response, false).Should().Be(4);
        OtlpAcknowledgement.Rejected([10, 4, 18, 2, 8, 7], false).Should().Be(0);
    }

    [Theory]
    [InlineData(true, "00")]
    [InlineData(true, "0100000000")]
    [InlineData(true, "0000000001")]
    [InlineData(false, "00")]
    [InlineData(false, "0b")]
    [InlineData(false, "0c")]
    [InlineData(false, "0e")]
    [InlineData(false, "0f")]
    [InlineData(false, "0a80")]
    [InlineData(false, "0affffffff0f")]
    [InlineData(false, "0a040802")]
    [InlineData(false, "0a0b08ffffffffffffffffff01")]
    [InlineData(false, "0a0b08ffffffffffffffffff02")]
    public void Incomplete_invalid_or_negative_counts_do_not_invent_losses(bool grpc, string hex)
        => OtlpAcknowledgement.Rejected(Convert.FromHexString(hex), grpc).Should().Be(0);

    private sealed class CertificateHandler(bool oversized) : HttpMessageHandler
    {
        internal static readonly byte[] Response = [0, 0, 0, 0, 5, 10, 3, 8, 150, 1];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Version.Should().Be(HttpVersion.Version20);
            request.Headers.GetValues("x-test").Should().Equal("verified");
            (await request.Content!.ReadAsStringAsync(cancellationToken)).Should().Be("payload");
            var response = new HttpResponseMessage { Content = new ByteArrayContent(oversized ? new byte[1025] : Response) };
            response.Headers.Add("grpc-status", "0");
            return response;
        }
    }
}
