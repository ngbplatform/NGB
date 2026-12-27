using System.Collections.Concurrent;
using System.Diagnostics;

namespace NGB.Runtime.Tests.Observability;

internal sealed class RecordedOperations : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly ConcurrentQueue<Activity> _finished = new();

    public RecordedOperations()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "NGB.Operations" or "NGB.Platform.DocumentActionsWorkCenter",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _finished.Enqueue
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public Activity[] Find(string name) => _finished.Where(span => span.OperationName == name).ToArray();

    public void Dispose() => _listener.Dispose();
}
