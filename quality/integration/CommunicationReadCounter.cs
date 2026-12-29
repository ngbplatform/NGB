using System.Diagnostics;

namespace NGB.Testing.Communications;

internal sealed class CommunicationReadCounter : IDisposable
{
    private readonly Activity _root = new Activity("communication.reads").SetIdFormat(ActivityIdFormat.W3C).Start();
    private readonly ActivityListener _listener;
    private int _documents;
    private int _commands;

    public CommunicationReadCounter()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "NGB.Operations"
                || source.Name.StartsWith("Npgsql", StringComparison.Ordinal),
            Sample = static (ref _) => ActivitySamplingResult.PropagationData,
            ActivityStarted = activity =>
            {
                if (activity.TraceId != _root.TraceId)
                    return;

                if (activity.OperationName == "document.get_by_id")
                    Interlocked.Increment(ref _documents);
                else if (activity.Source.Name.StartsWith("Npgsql", StringComparison.Ordinal)
                    && !activity.OperationName.StartsWith("CONNECT ", StringComparison.Ordinal))
                    Interlocked.Increment(ref _commands);
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public string TraceParent => _root.Id!;
    public int Documents => Volatile.Read(ref _documents);
    public int Commands => Volatile.Read(ref _commands);

    public void Dispose()
    {
        _listener.Dispose();
        _root.Dispose();
    }
}
