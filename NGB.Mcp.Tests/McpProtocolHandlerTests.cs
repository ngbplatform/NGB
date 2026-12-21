using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Moq;
using NGB.Core.Security;
using NGB.Mcp.AspNetCore;
using NGB.Runtime.Security;
using NGB.Testing.Mcp;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Mcp.Tests;

public sealed class McpProtocolHandlerTests
{
    [Theory]
    [InlineData("access_denied", "forbidden")]
    [InlineData("capacity_exhausted", "limit_exceeded")]
    [InlineData("result_too_large", "limit_exceeded")]
    [InlineData("timeout", "timeout")]
    [InlineData("unsupported_tool", "rejected")]
    [InlineData("invalid_input", "rejected")]
    [InlineData("invalid_cursor", "rejected")]
    [InlineData("unavailable", "rejected")]
    [InlineData("source_unavailable", "error")]
    public void DiagnosticOutcomesUseOnlyTheBoundedTaxonomy(string code, string outcome)
    {
        Assert.Equal(outcome, McpProtocolHandlers.FailureOutcome(new McpReadException(code, "private")));
    }

    [Fact]
    public void InfrastructureTimeoutsAndRejectedInputStayDistinct()
    {
        Assert.Equal("timeout", McpProtocolHandlers.FailureOutcome(new TimeoutException()));
        Assert.Equal("timeout", McpProtocolHandlers.FailureOutcome(new NgbTimeoutException("read", new TimeoutException())));
        Assert.Equal("forbidden", McpProtocolHandlers.FailureOutcome(new NgbPermissionDeniedException(NgbSystemPermissions.AuditView)));
        Assert.Equal("rejected", McpProtocolHandlers.FailureOutcome(new ArgumentException()));
        Assert.Equal("error", McpProtocolHandlers.FailureOutcome(new IOException()));
    }

    [Theory]
    [InlineData("custom_fault", "custom_fault", "error")]
    [InlineData("canary_unknown", "unknown", "rejected")]
    public async Task MetricsOnlyExposeRegisteredToolNames(string name, string label, string outcome)
    {
        var services = McpTestServices.Create();
        services.AddNgbMcpContributor<Contributor>();
        services.AddScoped<FaultHandler>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = new RequestContext<CallToolRequestParams>(Mock.Of<McpServer>(),
            new JsonRpcRequest { Id = new RequestId(1), Method = "tools/call" },
            new CallToolRequestParams
            {
                Name = name,
                Arguments = new Dictionary<string, JsonElement> { ["mode"] = JsonSerializer.SerializeToElement("json") }
            }) { Services = scope.ServiceProvider };

        var measurements = new List<KeyValuePair<string, object?>[]>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meter) =>
            {
                if (instrument.Name == "ngb.mcp.calls")
                    meter.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) => measurements.Add(tags.ToArray()));
        listener.Start();
        Activity? call = null;
        using var tracing = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Operations",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => call = span
        };
        ActivitySource.AddActivityListener(tracing);

        if (label == "unknown")
            await Assert.ThrowsAsync<ModelContextProtocol.McpProtocolException>(() => McpProtocolHandlers.CallAsync(context, default).AsTask());
        else
            await McpProtocolHandlers.CallAsync(context, default);

        var fields = Assert.Single(measurements).ToDictionary();
        Assert.Equal(label, fields["mcp.tool.name"]);
        Assert.Equal(outcome, fields["outcome"]);
        Assert.Equal(2, fields.Count);
        Assert.Equal(label, call?.GetTagItem("mcp.tool.name"));
        Assert.Equal(outcome == "error" ? ActivityStatusCode.Error : ActivityStatusCode.Unset, call?.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProtocolErrorsRemainSanitizedWithOrWithoutATrace(bool traced)
    {
        var services = McpTestServices.Create();
        services.AddNgbMcpContributor<Contributor>();
        services.AddScoped<FaultHandler>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = new RequestContext<CallToolRequestParams>(Mock.Of<McpServer>(),
            new JsonRpcRequest { Id = new RequestId(1), Method = "tools/call" },
            new CallToolRequestParams
            {
                Name = "custom_fault",
                Arguments = new Dictionary<string, JsonElement> { ["mode"] = JsonSerializer.SerializeToElement("json") }
            }) { Services = scope.ServiceProvider };
        var original = Activity.Current;
        try
        {
            Activity.Current = null;
            using var activity = traced ? new Activity("mcp-error-test").Start() : null;
            var result = await McpProtocolHandlers.CallAsync(context, default);
            Assert.True(result.IsError);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
            using var error = JsonDocument.Parse(text);
            Assert.Equal("internal_error", error.RootElement.GetProperty("code").GetString());
            Assert.DoesNotContain("secret-database", text);
            Assert.InRange(text.Length, 1, 600);
        }
        finally
        {
            Activity.Current = original;
        }
    }

    public sealed record FaultRequest(string Mode);
    public sealed record FaultResult;

    public sealed class FaultHandler : IMcpReadToolHandler<FaultRequest, FaultResult>
    {
        public Task<FaultResult> ExecuteAsync(FaultRequest request, CancellationToken ct)
            => throw new JsonException("secret-database");
    }

    public sealed class Contributor : IMcpReadToolContributor
    {
        public void Contribute(IMcpReadToolRegistryBuilder builder)
            => builder.Add<FaultRequest, FaultResult, FaultHandler>("custom_fault", "Read an error fixture.", [NgbSystemPermissions.AuditView]);
    }
}
