using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace NGB.Tools.Diagnostics;

/// <summary>W3C propagation across durable asynchronous boundaries. No SDK is required.</summary>
internal static class NgbTrace
{
    public const string SourceName = DiagnosticSources.Operations;

    // The persisted W3C v00 traceparent ends with exactly two hex digits for flags.
    private const string TraceParentPrefix = "00-";
    private const string SampledFlags = "01";
    private const string UnsampledFlags = "00";
    private const int TraceParentLength = 55;

    public static string Version { get; } = typeof(NgbTrace)
        .Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
        .InformationalVersion.Split('+')[0];

    private static readonly ActivitySource Source = new(SourceName, Version);

    public static Activity? Start(string name, ActivityKind kind = ActivityKind.Internal)
        => TryStart(Source, name, kind, null);

    public static ActivityScope Begin(string name, ActivityKind kind = ActivityKind.Internal)
        => new(Start(name, kind));

    public static ActivityScope Begin(ActivitySource source, string name)
        => new(TryStart(source, name, ActivityKind.Internal, null));

    private static Activity? TryStart(ActivitySource source, string name, ActivityKind kind, ActivityLink[]? links)
    {
        var previous = Activity.Current;
        try
        {
            return source.StartActivity(name, kind, default(ActivityContext), links: links);
        }
        catch (Exception)
        {
            // A sampling or start callback can throw after installing a new ambient span.
            Activity.Current = previous;
            return null;
        }
    }

    public readonly struct ActivityScope(Activity? span) : IDisposable
    {
        public Activity? Span { get; } = span;

        public void Dispose()
        {
            if (Span is null)
                return;

            try
            {
                Span.Dispose();
            }
            catch (Exception)
            {
                // ActivityStopped listeners run before Activity restores its parent.
                Activity.Current = Span.Parent;
            }
        }
    }

    private static readonly Meter Meter = new(SourceName, Version);
    internal static readonly Histogram<double> Duration =
        Meter.CreateHistogram<double>(DiagnosticInstruments.OperationDuration, DiagnosticInstruments.Seconds);

    /// <summary>Measure an established operation. Use constant operation names only.</summary>
    public static Measurement Measure(string name) => new(name);

    // Observe the exception before the span ends. A plain using scope cannot
    // tell whether its caller returned successfully or unwound an exception.
    internal static void RecordFailure(Activity? span, Exception error, CancellationToken ct)
    {
        if (span is null)
            return;

        var outcome = DiagnosticOutcomes.Failure(error, ct);
        span.SetTag(DiagnosticAttributes.Outcome, outcome);

        if (outcome != DiagnosticOutcomes.Cancelled)
            span.SetStatus(ActivityStatusCode.Error);
    }

    internal static async Task StageAsync<TState>(
        string name,
        TState state,
        Func<TState, CancellationToken, Task> action,
        CancellationToken ct)
    {
        using var stage = Begin(name);
        try
        {
            await action(state, ct);
        }
        catch (Exception error)
        {
            RecordFailure(stage.Span, error, ct);
            throw;
        }
    }

    // Static callbacks keep application data out of tags and avoid allocating
    // closures. With both signals off, return the application's original task.
    internal static Task<TResult> MeasureAsync<TState, TResult>(
        string name,
        TState state,
        Func<TState, CancellationToken, Task<TResult>> action,
        CancellationToken ct)
        => HasListeners || Duration.Enabled
            ? RunMeasuredAsync(name, state, action, ct)
            : action(state, ct);

    private static async Task<TResult> RunMeasuredAsync<TState, TResult>(
        string name,
        TState state,
        Func<TState, CancellationToken, Task<TResult>> action,
        CancellationToken ct)
    {
        using var measurement = Measure(name);
        try
        {
            return await action(state, ct);
        }
        catch (Exception error)
        {
            RecordFailure(measurement.Span, error, ct);
            throw;
        }
    }

    internal static Task MeasureAsync<TState>(
        string name,
        TState state,
        Func<TState, CancellationToken, Task> action,
        CancellationToken ct)
        => HasListeners || Duration.Enabled
            ? RunMeasuredAsync(name, state, action, ct)
            : action(state, ct);

    private static async Task RunMeasuredAsync<TState>(
        string name,
        TState state,
        Func<TState, CancellationToken, Task> action,
        CancellationToken ct)
    {
        using var measurement = Measure(name);
        try
        {
            await action(state, ct);
        }
        catch (Exception error)
        {
            RecordFailure(measurement.Span, error, ct);
            throw;
        }
    }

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
                Duration.TryRecord(
                    Stopwatch.GetElapsedTime(_started).TotalSeconds,
                    new KeyValuePair<string, object?>(DiagnosticAttributes.OperationCode, _name));
            }

            new ActivityScope(Span).Dispose();
        }
    }

    public static bool TryParse(string? value, out ActivityContext context)
    {
        context = default;

        return value is { Length: TraceParentLength }
            && value.StartsWith(TraceParentPrefix, StringComparison.Ordinal)
            && value.AsSpan(^SampledFlags.Length) is UnsampledFlags or SampledFlags
            && ActivityContext.TryParse(value, null, isRemote: true, out context);
    }

    public static string? Capture(Activity? producer, bool hasListener)
    {
        // An SDK can elide unsampled local children. Preserve the decision without
        // creating an Activity or retaining the request's baggage.
        var current = producer ?? (hasListener ? Activity.Current : null);
        if (current?.IdFormat != ActivityIdFormat.W3C)
            return null;

        return $"{TraceParentPrefix}{current.TraceId}-{current.SpanId}-{(current.Recorded ? SampledFlags : UnsampledFlags)}";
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

            ActivityLink[]? links = source.HasListeners() && TryParse(traceParent, out var context)
                ? [new ActivityLink(context)]
                : null;

            Span = TryStart(source, name, ActivityKind.Consumer, links);
        }

        public Activity? Span { get; }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                new ActivityScope(Span).Dispose();
            }
            finally
            {
                Activity.Current = _previous;
            }
        }
    }
}
