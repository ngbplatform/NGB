using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NGB.Testing.Observability;

/// <summary>Capture committed effects and stages only for the current asynchronous test flow.</summary>
internal sealed class TransactionEffectsProbe : IDisposable
{
    private static readonly AsyncLocal<TransactionEffectsProbe?> Active = new();
    private readonly ConcurrentDictionary<string, long> _effects = new();
    private readonly ConcurrentQueue<string> _stages = new();
    private readonly MeterListener _metrics = new();
    private readonly ActivityListener _activities;

    public TransactionEffectsProbe()
    {
        Active.Value = this;
        _activities = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Operations",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                Active.Value == this ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (Active.Value == this)
                    _stages.Enqueue(activity.OperationName);
            }
        };
        ActivitySource.AddActivityListener(_activities);

        _metrics.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "NGB.Operations" && instrument.Name == "ngb.transaction.effects")
                listener.EnableMeasurementEvents(instrument);
        };
        _metrics.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            if (Active.Value != this)
                return;

            foreach (var tag in tags)
            {
                if (tag is { Key: "effect", Value: string effect })
                    _effects.AddOrUpdate(effect, value, (_, previous) => previous + value);
            }
        });
        _metrics.Start();
    }

    public long Committed(string effect) => _effects.GetValueOrDefault(effect);

    public int Stages(string name) => _stages.Count(stage => stage == name);

    public void Dispose()
    {
        _metrics.Dispose();
        _activities.Dispose();
        Active.Value = null;
    }
}
