using System.Diagnostics;
using FluentAssertions;
using NGB.OpenTelemetry.Http;
using NGB.Tools.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class HttpPolicyTests
{
    [Theory]
    [InlineData("connection_error", "connection_error")]
    [InlineData("name_resolution_error", "name_resolution_error")]
    [InlineData("secure_connection_error", "secure_connection_error")]
    [InlineData("System.TimeoutException", "timeout")]
    [InlineData("System.OperationCanceledException", "cancelled")]
    [InlineData("System.Threading.Tasks.TaskCanceledException", "cancelled")]
    [InlineData("429", "429")]
    [InlineData("503", "503")]
    [InlineData("4010", "unknown")]
    [InlineData("200", "unknown")]
    [InlineData("5xx", "unknown")]
    [InlineData("private message", "unknown")]
    [InlineData(123, "unknown")]
    public void Client_failure_categories_never_include_arbitrary_text(object raw, string expected)
    {
        using var source = new ActivitySource(TelemetrySources.HttpClient);
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name)
            .AddProcessor(new ExportPolicy())
            .Build();
        using var span = source.StartActivity("GET", ActivityKind.Client)!;
        span.SetStatus(ActivityStatusCode.Error, "private url");
        span.SetTag("error.type", raw);
        span.Stop();

        span.GetTagItem("error.type").Should().Be(expected);
        span.StatusDescription.Should().BeNull();
    }

    [Fact]
    public void Timeout_is_only_reported_when_the_exception_identifies_it()
    {
        using var activity = new Activity("GET");
        HttpTraceEnrichment.ClientException(activity, new OperationCanceledException());
        HttpTraceEnrichment.ClientException(activity, new HttpRequestException(HttpRequestError.SecureConnectionError));
        HttpTraceEnrichment.ClientException(activity, new HttpRequestException(HttpRequestError.ConnectionError));
        activity.GetTagItem("error.type").Should().BeNull();
        var timeout = new TimeoutException("private");
        HttpTraceEnrichment.ClientException(activity, timeout);
        activity.GetTagItem("error.type").Should().Be("timeout");
        activity.SetTag("error.type", null);
        HttpTraceEnrichment.ClientException(activity, new TaskCanceledException("private", timeout));
        activity.GetTagItem("error.type").Should().Be("timeout");
        var failed = new HttpRequestException(HttpRequestError.ConnectionError, "private", timeout);
        HttpTraceEnrichment.ClientException(activity, failed);
        activity.GetTagItem("error.type").Should().Be("connection_timeout");
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(200, false)]
    [InlineData(301, true)]
    [InlineData(199L, true)]
    [InlineData(204L, false)]
    [InlineData(503L, true)]
    [InlineData(null, true)]
    public void Only_completed_healthy_checks_can_be_filtered(object? status, bool keep)
    {
        using var source = new ActivitySource(TelemetrySources.AspNetCore);
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name)
            .AddProcessor(new ExportPolicy())
            .Build();
        using var span = source.StartActivity("GET", ActivityKind.Server)!;
        HealthProbe.Start(span);
        span.SetTag("http.response.status_code", status);
        span.Stop();
        span.Recorded.Should().Be(keep);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("error", true)]
    [InlineData("cancelled", true)]
    [InlineData("timeout", true)]
    [InlineData("success", false)]
    [InlineData("exception", true)]
    [InlineData("error.type", true)]
    [InlineData("slow", true)]
    [InlineData("status", true)]
    public void Child_failures_and_slow_operations_preserve_the_parent_probe(string? evidence, bool keep)
    {
        using var source = new ActivitySource(TelemetrySources.HttpClient);
        using var database = new ActivitySource(TelemetrySources.Npgsql);
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name, database.Name)
            .AddProcessor(new ExportPolicy())
            .Build();
        using var parent = source.StartActivity("GET", ActivityKind.Client)!;
        HealthProbe.Start(parent);
        parent.SetTag("http.response.status_code", 200);
        using var child = database.StartActivity("SELECT")!;
        HealthProbe.Start(child);
        child.SetTag(DiagnosticAttributes.Outcome, evidence);
        child.AddEvent(new ActivityEvent("received-first-response"));
        switch (evidence)
        {
            case "exception":
                child.AddEvent(new ActivityEvent("exception"));
                break;
            case "error.type":
                child.SetTag("error.type", "failure");
                break;
            case "slow":
                child.SetEndTime(child.StartTimeUtc.AddSeconds(1));
                break;
            case "status":
                child.SetStatus(ActivityStatusCode.Error);
                break;
        }

        child.Stop();
        parent.Stop();
        child.Recorded.Should().Be(keep);
        parent.Recorded.Should().Be(keep);
    }
}
