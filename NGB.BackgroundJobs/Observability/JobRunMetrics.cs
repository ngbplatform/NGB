using System.Collections.Concurrent;
using NGB.BackgroundJobs.Contracts;

namespace NGB.BackgroundJobs.Observability;

internal sealed class JobRunMetrics : IJobRunMetrics
{
    private readonly record struct Sample(long Value, bool Increment);

    private readonly ConcurrentDictionary<string, Sample> _counters = new(StringComparer.Ordinal);

    private int _published;

    public void Increment(string name, long delta = 1)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        if (delta == 0)
            return;

        _counters.AddOrUpdate(
            name.Trim(),
            new Sample(delta, true),
            (_, existing) => existing with { Value = existing.Value + delta });
    }

    public void Set(string name, long value)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        _counters[name.Trim()] = new Sample(value, false);
    }

    public IReadOnlyDictionary<string, long> Snapshot() => Capture(publish: false);

    internal static IReadOnlyDictionary<string, long> Finish(IJobRunMetrics metrics)
        => metrics is JobRunMetrics run
            ? run.Capture(publish: Interlocked.Exchange(ref run._published, 1) == 0)
            : metrics.Snapshot();

    private IReadOnlyDictionary<string, long> Capture(bool publish)
    {
        // Only the runner's final snapshot emits metrics. Intermediate reads are side-effect free.
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, sample) in _counters)
        {
            result.Add(name, sample.Value);
            if (publish)
                JobTelemetry.RecordValue(name, sample.Value, sample.Increment);
        }

        return result;
    }
}
