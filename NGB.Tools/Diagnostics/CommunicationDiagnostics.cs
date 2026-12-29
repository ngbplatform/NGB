using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NGB.Tools.Diagnostics;

internal static class CommunicationDiagnostics
{
    private static readonly Meter Meter = new(DiagnosticSources.Communications);
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("ngb.communications.stage.duration", "s");

    public static readonly ActivitySource Activities = new(DiagnosticSources.Communications);
    public static readonly Counter<long> Queued = Meter.CreateCounter<long>("ngb.communications.enqueued");
    public static readonly Counter<long> Skipped = Meter.CreateCounter<long>("ngb.communications.skipped");
    public static readonly Counter<long> Cleanup = Meter.CreateCounter<long>("ngb.communications.cleanup");
    public static readonly Histogram<long> WorkbookSize = Meter.CreateHistogram<long>("ngb.communications.workbook.size", "By");

    public static Measurement Measure(string stage) => new(stage);

    internal readonly struct Measurement(string stage) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        private readonly Activity? _activity = Activities.StartActivity("communications." + stage);

        public void Dispose()
        {
            Duration.Record(Stopwatch.GetElapsedTime(_start).TotalSeconds, new KeyValuePair<string, object?>("stage", stage));
            _activity?.Dispose();
        }
    }
}
