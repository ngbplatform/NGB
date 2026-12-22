using System.Diagnostics;
using FluentAssertions;
using NGB.Tools.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class DatabaseTraceTests
{
    [Theory]
    [InlineData("Npgsql", "SELECT", false)]
    [InlineData("NGB.Operations", "transaction.commit", false)]
    [InlineData("NGB.Operations", "transaction.begin_transaction", false)]
    [InlineData("NGB.Operations", "transaction.rollback", true)]
    [InlineData("NGB.Operations", "report.execute", true)]
    [InlineData("Microsoft.AspNetCore", "HTTP", true)]
    public void Fast_standalone_database_spans_are_filtered_at_completion(string sourceName, string operation, bool keep)
    {
        using var source = new ActivitySource(sourceName);
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(sourceName)
            .AddProcessor(new ExportPolicy())
            .Build();
        using var activity = source.StartActivity(operation)!;
        activity.SetEndTime(activity.StartTimeUtc.AddMilliseconds(1));
        activity.Stop();

        activity.Recorded.Should().Be(keep);
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("slow")]
    [InlineData("failed")]
    [InlineData("sqlstate")]
    [InlineData("cancelled")]
    [InlineData("exception")]
    [InlineData("linked")]
    public void Database_spans_with_diagnostic_context_are_retained(string scenario)
    {
        using var source = new ActivitySource("Npgsql");
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name)
            .AddProcessor(new ExportPolicy())
            .Build();
        var context = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(),
            ActivityTraceFlags.Recorded);
        using var activity = source.StartActivity("command", ActivityKind.Client,
            scenario == "nested" ? context : default,
            links: scenario == "linked" ? [new ActivityLink(context)] : null)!;
        activity.SetEndTime(activity.StartTimeUtc.AddMilliseconds(scenario == "slow" ? 100 : 1));
        switch (scenario)
        {
            case "failed":
                activity.SetStatus(ActivityStatusCode.Error);
                break;
            case "sqlstate":
                activity.SetTag("db.response.status_code", "42P01");
                break;
            case "cancelled":
                activity.SetTag(DiagnosticAttributes.Outcome, DiagnosticOutcomes.Cancelled);
                break;
            case "exception":
                activity.AddException(new InvalidOperationException());
                break;
        }

        activity.Stop();
        activity.Recorded.Should().BeTrue();
    }
}
