using System.Diagnostics.Metrics;

namespace NGB.Tools.Diagnostics;

/// <summary>
/// MeterListener callbacks run inline. A faulty subscriber must neither fail the
/// operation nor replace its exception. Logging here would re-enter diagnostics.
/// </summary>
internal static class DiagnosticRecording
{
    public static void TryAdd(
        this Counter<long> counter,
        long delta,
        params ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        try
        {
            counter.Add(delta, tags);
        }
        catch (Exception)
        {
            // The listener may already have counted this sample. Never retry it.
        }
    }

    public static void TryRecord<T>(
        this Histogram<T> histogram,
        T value,
        params ReadOnlySpan<KeyValuePair<string, object?>> tags)
        where T : struct
    {
        try
        {
            histogram.Record(value, tags);
        }
        catch (Exception)
        {
            // A dropped sample must not interrupt the caller's cleanup.
        }
    }
}
