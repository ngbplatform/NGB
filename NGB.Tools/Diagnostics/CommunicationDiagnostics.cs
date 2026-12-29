using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NGB.Tools.Diagnostics;

internal static class CommunicationDiagnostics
{
    private static readonly Meter Meter = new(DiagnosticSources.Communications);

    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
        DiagnosticInstruments.CommunicationsStageDuration,
        DiagnosticInstruments.Seconds);

    public static readonly ActivitySource Activities = new(DiagnosticSources.Communications);
    public static readonly Counter<long> Queued = Meter.CreateCounter<long>(DiagnosticInstruments.CommunicationsEnqueued);
    public static readonly Counter<long> Skipped = Meter.CreateCounter<long>(DiagnosticInstruments.CommunicationsSkipped);
    public static readonly Counter<long> Cleanup = Meter.CreateCounter<long>(DiagnosticInstruments.CommunicationsCleanup);

    public static readonly Histogram<long> WorkbookSize = Meter.CreateHistogram<long>(
        DiagnosticInstruments.CommunicationsWorkbookSize,
        DiagnosticInstruments.Bytes);

    public static Measurement Measure(string stage) => new(stage);

    internal readonly struct Measurement(string stage) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        private readonly Activity? _activity = Activities.StartActivity("communications." + stage);

        public void Dispose()
        {
            Duration.Record(
                Stopwatch.GetElapsedTime(_start).TotalSeconds,
                new KeyValuePair<string, object?>(DiagnosticMetricTags.Stage, stage));

            _activity?.Dispose();
        }
    }
}
