using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NGB.Tools.Diagnostics;

/// <summary>Application-owned registry. Construct once in the module's composition root.</summary>
public sealed class NgbDiagnostics : IDisposable
{
    public const string MeterName = DiagnosticSources.Application;

    // Limits apply separately to operations, stages and the combined instrument names.
    // Bound the per-module registry before creating any SDK instruments.
    private const int MaxRegistrations = 512;
    private const int MaxRegistrationCodeLength = 96;
    private const int MaxUnitLength = 32;

    private readonly Meter _meter;
    private readonly FrozenSet<string> _operations;
    private readonly FrozenSet<string> _stages;
    private readonly Histogram<double> _duration;
    private readonly FrozenDictionary<string, Counter<long>> _counters;
    private readonly FrozenDictionary<string, Histogram<double>> _measurements;

    public NgbDiagnostics(
        IEnumerable<string> operations,
        IEnumerable<string> stages,
        IReadOnlyDictionary<string, string>? counters = null,
        IReadOnlyDictionary<string, string>? measurements = null)
    {
        _operations = Register(operations);
        _stages = Register(stages);
        counters ??= new Dictionary<string, string>();
        measurements ??= new Dictionary<string, string>();
        var names = Register(counters.Keys.Concat(measurements.Keys));

        if (names.Any(name => !name.Contains('.')
            || name.StartsWith(DiagnosticInstruments.PlatformPrefix, StringComparison.Ordinal)))
        {
            throw new ArgumentException("Use an application prefix for custom instruments.");
        }

        foreach (var unit in counters.Values.Concat(measurements.Values))
        {
            if (unit is not { Length: > 0 and <= MaxUnitLength }
                || unit.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('{' or '}' or '/' or '.' or '%' or '_' or '-')))
            {
                throw new ArgumentException("Invalid diagnostic unit.");
            }
        }

        _meter = new Meter(MeterName, NgbTrace.Version);
        _duration = _meter.CreateHistogram<double>(
            DiagnosticInstruments.ApplicationOperationDuration,
            DiagnosticInstruments.Seconds);
        _counters = counters.ToFrozenDictionary(
            pair => pair.Key,
            pair => _meter.CreateCounter<long>(pair.Key, pair.Value));
        _measurements = measurements.ToFrozenDictionary(
            pair => pair.Key,
            pair => _meter.CreateHistogram<double>(pair.Key, pair.Value));
    }

    private static FrozenSet<string> Register(IEnumerable<string> codes)
    {
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            if (code is not { Length: > 0 and <= MaxRegistrationCodeLength }
                || !char.IsAsciiLetterLower(code[0])
                || code.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('.' or '_' or '-'))
                || !registered.Add(code)
                || registered.Count > MaxRegistrations)
            {
                throw new ArgumentException("Invalid, duplicate or excessive diagnostics registrations.");
            }
        }

        return registered.ToFrozenSet(StringComparer.Ordinal);
    }

    public Operation StartOperation(string code)
        => new(_duration, _operations.Contains(code) ? code : DiagnosticValues.UnknownCode, _stages);

    public async Task ExecuteAsync(
        string code,
        Func<Operation, CancellationToken, Task> action,
        CancellationToken ct = default)
    {
        using var operation = StartOperation(code);
        try
        {
            await action(operation, ct);
            operation.Complete();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            operation.Cancel();
            throw;
        }
        catch (Exception error)
        {
            operation.RecordException(error);
            throw;
        }
    }

    public void IncrementCounter(string name, long delta = 1)
    {
        if (delta > 0 && _counters.TryGetValue(name, out var counter))
            counter.TryAdd(delta);
    }

    public void RecordMeasurement(string name, double value)
    {
        if (double.IsFinite(value) && _measurements.TryGetValue(name, out var instrument))
            instrument.TryRecord(value);
    }

    public void Dispose() => _meter.Dispose();

    public sealed class Operation : IDisposable
    {
        private readonly Histogram<double> _duration;
        private readonly string _code;
        private readonly FrozenSet<string> _stages;
        private readonly long _started;
        private readonly Activity? _span;
        private string? _outcome;
        private int _disposed;

        internal Operation(Histogram<double> duration, string code, FrozenSet<string> stages)
        {
            _duration = duration;
            _code = code;
            _stages = stages;
            _started = duration.Enabled ? Stopwatch.GetTimestamp() : 0;
            _span = NgbTrace.Start(DiagnosticOperations.ApplicationOperation);
            _span?.SetTag(DiagnosticAttributes.OperationCode, code);
        }

        public IDisposable? StartStage(string code)
        {
            var stage = NgbTrace.Start(DiagnosticOperations.ApplicationStage);
            stage?.SetTag(DiagnosticAttributes.StageCode, _stages.Contains(code) ? code : DiagnosticValues.UnknownCode);
            return stage is null ? null : new NgbTrace.ActivityScope(stage);
        }

        public void SetAttribute(string key, Guid value)
        {
            if (DiagnosticAttributes.IsApplicationIdentifier(key))
                _span?.SetTag(key, value.ToString("D"));
        }

        public void SetAttribute(string key, long value)
        {
            if (DiagnosticAttributes.IsApplicationCount(key))
                _span?.SetTag(key, value);
        }

        public void Complete() => _outcome ??= DiagnosticOutcomes.Success;

        public void Cancel() => _outcome ??= DiagnosticOutcomes.Cancelled;

        public void RecordException(Exception error)
        {
            _outcome = DiagnosticOutcomes.Failure(error);
            _span?.SetStatus(ActivityStatusCode.Error);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _outcome ??= DiagnosticOutcomes.Incomplete;
            _span?.SetTag(DiagnosticAttributes.Outcome, _outcome);

            if (_started != 0)
            {
                _duration.TryRecord(
                    Stopwatch.GetElapsedTime(_started).TotalSeconds,
                    new KeyValuePair<string, object?>(DiagnosticAttributes.OperationCode, _code),
                    new KeyValuePair<string, object?>(DiagnosticAttributes.Outcome, _outcome));
            }

            new NgbTrace.ActivityScope(_span).Dispose();
        }
    }
}
