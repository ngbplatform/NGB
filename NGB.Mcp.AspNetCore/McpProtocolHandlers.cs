using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NGB.Core.Reporting.Exceptions;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.Mcp.AspNetCore;

internal static class McpProtocolHandlers
{
    private static readonly Meter Meter = new(DiagnosticSources.Mcp);
    private static readonly Counter<long> Calls = Meter.CreateCounter<long>(DiagnosticInstruments.McpCalls);
    private static readonly Histogram<double> Duration =
        Meter.CreateHistogram<double>(DiagnosticInstruments.McpDuration, DiagnosticInstruments.Seconds);

    internal static async ValueTask<ListToolsResult> ListAsync(
        RequestContext<ListToolsRequestParams> context,
        CancellationToken ct)
    {
        var descriptions = await context.Services!.GetRequiredService<McpReadDispatcher>()
            .ListAsync(ct);

        return new ListToolsResult
        {
            Tools = descriptions.Select(tool => new Tool
                {
                    Name = tool.Name,
                    Description = tool.Description,
                    InputSchema = tool.InputSchema,
                    OutputSchema = tool.OutputSchema,
                    Meta = new JsonObject { [NgbMcpToolMetadata.CompatibilityOnly] = tool.CompatibilityOnly },
                    Annotations = new ToolAnnotations
                    {
                        ReadOnlyHint = true,
                        DestructiveHint = false,
                        IdempotentHint = true,
                        OpenWorldHint = false
                    }
                })
                .ToArray()
        };
    }

    internal static async ValueTask<CallToolResult> CallAsync(
        RequestContext<CallToolRequestParams> context,
        CancellationToken ct)
    {
        var services = context.Services!;
        using var activityScope = NgbTrace.Begin(DiagnosticOperations.McpToolCall);
        var activity = activityScope.Span;
        var started = Stopwatch.GetTimestamp();
        var outcome = DiagnosticOutcomes.Success;
        var tool = DiagnosticValues.UnknownCode;

        try
        {
            tool = services.GetRequiredService<McpReadToolRegistry>()
                .RegisteredName(context.Params.Name) ?? DiagnosticValues.UnknownCode;
            var input = JsonSerializer.SerializeToElement(context.Params.Arguments
                ?? new Dictionary<string, JsonElement>());
            var data = await services.GetRequiredService<McpReadDispatcher>().ExecuteAsync(context.Params.Name, input, ct);
            var result = new CallToolResult
            {
                StructuredContent = data,
                Content = [new TextContentBlock { Text = data.GetRawText() }]
            };

            if (JsonSerializer.SerializeToUtf8Bytes(result).Length > services.GetRequiredService<IOptions<McpReadOptions>>().Value.MaxResponseBytes)
                throw new McpReadException("result_too_large", "Narrow the query or request a smaller page.");

            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome = DiagnosticOutcomes.Cancelled;
            throw;
        }
        catch (Exception exception)
        {
            outcome = FailureOutcome(exception);
            if (exception is McpReadException { Code: "unsupported_tool" })
                throw new McpProtocolException("The requested read tool is unavailable.", McpErrorCode.InvalidParams);

            var error = exception switch
            {
                McpReadException { Code.Length: <= 64, Message.Length: <= 512 } known => new McpReadError(known.Code, known.Message),
                NgbForbiddenException or NgbNotFoundException => new McpReadError("unavailable", "The requested resource is unavailable."),
                NgbArgumentInvalidException { ParamName: "cursor" } => new McpReadError("invalid_cursor", "The continuation cursor is invalid for this query."),
                ReportLayoutValidationException validation when validation.Context.TryGetValue("fieldPath", out var path)
                    && path is string { Length: <= 256 } fieldPath => new McpReadError("invalid_input",
                        $"Invalid or missing report input at {fieldPath}. Read this report's definition. Put declared parameters in request.parameters as strings and declared filters in request.filters as objects containing value."),
                NgbValidationException or ArgumentException => new McpReadError("invalid_input", "The request does not match the supported query contract."),
                _ => new McpReadError("internal_error", "The read operation could not be completed.")
            };

            if (error.Code == "internal_error")
            {
                services
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger(DiagnosticSources.Mcp)
                    .LogError("MCP read failed with {ExceptionType}; trace {TraceId}.", exception.GetType().Name, Activity.Current?.TraceId);
            }
            return new CallToolResult
            {
                IsError = true,
                Content = [new TextContentBlock
                {
                    Text = JsonSerializer.Serialize(error, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                }]
            };
        }
        finally
        {
            ReadOnlySpan<KeyValuePair<string, object?>> tags =
            [
                new(DiagnosticAttributes.Outcome, outcome),
                new(DiagnosticAttributes.ToolName, tool)
            ];
            activity?.SetTag(DiagnosticAttributes.ToolName, tool);
            activity?.SetTag(DiagnosticAttributes.Outcome, outcome);
            if (outcome is DiagnosticOutcomes.Error or DiagnosticOutcomes.Timeout)
                activity?.SetStatus(ActivityStatusCode.Error);

            Calls.TryAdd(1, tags);
            Duration.TryRecord(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
        }
    }

    internal static string FailureOutcome(Exception error)
        => error switch
        {
            McpReadException { Code: "access_denied" } or NgbForbiddenException => DiagnosticOutcomes.Forbidden,
            McpReadException { Code: "capacity_exhausted" or "result_too_large" } => DiagnosticOutcomes.LimitExceeded,
            McpReadException { Code: "timeout" } or TimeoutException or NgbTimeoutException => DiagnosticOutcomes.Timeout,
            McpReadException { Code: "unsupported_tool" or "invalid_input" or "invalid_cursor" or "unavailable" }
                or NgbValidationException
                or NgbNotFoundException
                or ArgumentException
                => DiagnosticOutcomes.Rejected,
            _ => DiagnosticOutcomes.Error
        };
}
