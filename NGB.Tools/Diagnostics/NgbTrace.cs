using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace NGB.Tools.Diagnostics;

/// <summary>W3C propagation across durable asynchronous boundaries. No SDK is required.</summary>
internal static class NgbTrace
{
    public const string SourceName = "NGB.Operations";

    public static string Version { get; } = typeof(NgbTrace)
        .Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];

    private static readonly ActivitySource Source = new(SourceName, Version);

    public static Activity? Start(string name, ActivityKind kind = ActivityKind.Internal)
        => Source.StartActivity(name, kind);

    private static readonly Meter Meter = new(SourceName, Version);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("ngb.operation.duration", "s");

    /// <summary>Measure an established operation. Use constant operation names only.</summary>
    public static Measurement Measure(string name) => new(name);

    public readonly struct Measurement : IDisposable
    {
        private readonly string _name;
        private readonly long _started;

        internal Measurement(string name)
        {
            _name = name;
            _started = Duration.Enabled ? Stopwatch.GetTimestamp() : 0;
            Span = Start(name);
        }

        public Activity? Span { get; }

        public void Dispose()
        {
            if (_started != 0)
            {
                Duration.Record(
                    Stopwatch.GetElapsedTime(_started).TotalSeconds,
                    new KeyValuePair<string, object?>("operation.code", _name));
            }

            Span?.Dispose();
        }
    }

    public static bool TryParse(string? value, out ActivityContext context)
    {
        context = default;

        return value is { Length: 55 }
            && value.StartsWith("00-", StringComparison.Ordinal)
            && value.AsSpan(53) is "00" or "01"
            && ActivityContext.TryParse(value, null, isRemote: true, out context);
    }

    public static string? Capture(Activity? producer, bool hasListener)
    {
        // An SDK can elide unsampled local children. Preserve the decision without
        // creating an Activity or retaining the request's baggage.
        var current = producer ?? (hasListener ? Activity.Current : null);
        if (current?.IdFormat != ActivityIdFormat.W3C)
            return null;

        return $"00-{current.TraceId}-{current.SpanId}-{(current.Recorded ? "01" : "00")}";
    }

    private static readonly AsyncLocal<bool> Polling = new();

    internal static bool IsPolling => Polling.Value;

    internal static PollScope BeginPoll() => new(Polling.Value);

    internal readonly struct PollScope : IDisposable
    {
        private readonly bool _previous;

        internal PollScope(bool previous)
        {
            _previous = previous;
            Polling.Value = true;
        }

        public void Dispose() => Polling.Value = _previous;
    }

    public static bool HasListeners => Source.HasListeners();

    public static ConsumerScope StartConsumer(string name, string? traceParent) => new(Source, name, traceParent);

    public sealed class ConsumerScope : IDisposable
    {
        private readonly Activity? _previous;
        private bool _disposed;

        public ConsumerScope(ActivitySource source, string name, string? traceParent)
        {
            _previous = Activity.Current;
            Activity.Current = null;

            try
            {
                ActivityLink[]? links = source.HasListeners() && TryParse(traceParent, out var context)
                    ? [new ActivityLink(context)]
                    : null;

                Span = source.StartActivity(name, ActivityKind.Consumer, default(ActivityContext), links: links);
            }
            catch
            {
                Activity.Current = _previous;
                throw;
            }
        }

        public Activity? Span { get; }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                Span?.Dispose();
            }
            finally
            {
                Activity.Current = _previous;
            }
        }
    }
}
