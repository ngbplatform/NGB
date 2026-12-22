using System.Diagnostics;

namespace NGB.Tools.Diagnostics;

/// <summary>Only the projected event crosses from the Serilog host to the optional log exporter.</summary>
internal sealed class DiagnosticLogRecord(
    string message,
    DateTime timestamp,
    ActivityTraceId traceId,
    ActivitySpanId spanId,
    int capacity)
    : List<KeyValuePair<string, object?>>(capacity)
{
    public string Message { get; } = message;
    public DateTime Timestamp { get; } = timestamp;
    public ActivityTraceId TraceId { get; } = traceId;
    public ActivitySpanId SpanId { get; } = spanId;
}
