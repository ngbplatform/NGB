using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Testing.Communications;

namespace NGB.Performance.Communications;

internal sealed class ResourceMonitor : IDisposable
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly ActivityListener _queries;
    private readonly MeterListener _meters = new();
    private readonly StreamWriter _output;
    private readonly string _temporary;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly Lock _gate = new();
    private readonly Queue<long> _starts = new();
    private readonly int _rate;
    private readonly long _initialTempBytes;
    private int _active;
    private long _commands;
    private long _used;
    private long _idle;
    private long _pending;
    private long _timeouts;
    private int _cleanupCount;
    private int _cleanupFailures;

    public int CleanupCount => Volatile.Read(ref _cleanupCount);

    public int PeakStartsPerMinute { get; private set; }
    public long PeakTempBytes { get; private set; }
    public long CurrentTempBytes { get; private set; }
    public long Commands => Interlocked.Read(ref _commands);
    public int PeakActive { get; private set; }
    public long PeakBacklog { get; private set; }
    public double OldestSeconds { get; private set; }

    public ResourceMonitor(string directory, int rate)
    {
        _temporary = Environment.GetEnvironmentVariable("NGB_COMMUNICATIONS_TEMP")
            ?? throw new InvalidOperationException("Missing temporary directory.");
        _rate = rate;
        _initialTempBytes = TemporaryBytes();
        _output = new StreamWriter(Path.Combine(directory, "resources.jsonl")) { AutoFlush = true };
        _queries = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Npgsql", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("db.query.text") is not null || activity.GetTagItem("db.statement") is not null)
                    Interlocked.Increment(ref _commands);
            }
        };
        ActivitySource.AddActivityListener(_queries);
        _meters.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Name is "ngb.communications.active" or "ngb.communications.cleanup"
                || instrument.Meter.Name.StartsWith("Npgsql", StringComparison.Ordinal))
                listener.EnableMeasurementEvents(instrument);
        };
        _meters.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meters.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meters.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _meters.Start();
    }

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        lock (_gate)
        {
            switch (instrument.Name)
            {
                case "ngb.communications.active":
                    _active += (int)value;
                    PeakActive = Math.Max(PeakActive, _active);
                    if (_rate > 0 && value > 0)
                    {
                        var timestamp = Stopwatch.GetTimestamp();
                        while (_starts.TryPeek(out var start) && Stopwatch.GetElapsedTime(start, timestamp) >= TimeSpan.FromMinutes(1))
                            _starts.Dequeue();

                        _starts.Enqueue(timestamp);
                        PeakStartsPerMinute = Math.Max(PeakStartsPerMinute, _starts.Count);
                    }
                    break;
                case "ngb.communications.cleanup":
                    foreach (var tag in tags)
                    {
                        if (tag.Key == "outcome" && tag.Value is "removed")
                            _cleanupCount += (int)value;
                        else if (tag.Key == "outcome" && tag.Value is "failed")
                            _cleanupFailures += (int)value;
                    }
                    break;
                case "db.client.connection.count":
                    foreach (var tag in tags)
                    {
                        if (tag.Key is not ("state" or "db.client.connection.state"))
                            continue;

                        if (tag.Value is "idle")
                            _idle += (long)value;
                        else if (tag.Value is "used")
                            _used += (long)value;
                    }
                    break;
                case "db.client.connection.npgsql.pending_requests":
                    _pending += (long)value;
                    break;
                case "db.client.connection.npgsql.timeouts":
                    _timeouts += (long)value;
                    break;
            }
        }
    }

    public async Task<long> SampleAsync(
        IServiceProvider services,
        CommunicationSmtpFixture smtp,
        string phase,
        CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICommunicationHealthReader>();
        var provider = scope.ServiceProvider.GetRequiredService<CommunicationProvider>();
        var now = DateTime.UtcNow;
        var rows = await reader.ReadAsync([provider], now, ct);
        var backlog = rows.Sum(row => row.Ready + row.Deferred + row.Processing + row.Blocked);
        var age = rows.Max(row => (now - row.OldestReady)?.TotalSeconds) ?? 0;
        PeakBacklog = Math.Max(PeakBacklog, backlog);
        OldestSeconds = Math.Max(OldestSeconds, age);
        _process.Refresh();
        lock (_gate)
        {
            _used = _idle = _pending = 0;
        }
        _meters.RecordObservableInstruments();
        CurrentTempBytes = Math.Max(0, TemporaryBytes() - _initialTempBytes);
        PeakTempBytes = Math.Max(PeakTempBytes, CurrentTempBytes);
        var info = GC.GetGCMemoryInfo();
        var pool = PoolSnapshot();
        _output.WriteLine(JsonSerializer.Serialize(new
        {
            phase,
            elapsedSeconds = _watch.Elapsed.TotalSeconds,
            cpuSeconds = _process.TotalProcessorTime.TotalSeconds,
            rssBytes = _process.WorkingSet64,
            heapBytes = info.HeapSizeBytes,
            allocatedBytes = GC.GetTotalAllocatedBytes(),
            gcPauseMs = GC.GetTotalPauseDuration().TotalMilliseconds,
            gen2 = GC.CollectionCount(2),
            handles = _process.HandleCount,
            tempBytes = CurrentTempBytes,
            commands = Commands,
            pool,
            cleanup = CleanupCount,
            smtp = new { smtp.Accepted, smtp.Rejected, smtp.Connections },
            active = _active,
            backlog,
            oldestReadySeconds = age,
            rows
        }));
        if (_timeouts != 0 || _cleanupFailures != 0 || rows.Any(row => row.Failed + row.Unknown + row.Stale + row.Blocked != 0))
            throw new InvalidOperationException("Unhealthy delivery queue or connection pool.");

        return backlog;
    }

    private long TemporaryBytes()
    {
        long tempBytes = 0;
        foreach (var file in Directory.EnumerateFiles(_temporary))
        {
            try
            {
                tempBytes += new FileInfo(file).Length;
            }
            catch (FileNotFoundException)
            {
                // An attachment stream was disposed between enumeration and stat.
            }
        }

        return tempBytes;
    }

    private object PoolSnapshot()
    {
        lock (_gate)
            return new { used = _used, idle = _idle, pending = _pending, timeouts = _timeouts };
    }

    public void Dispose()
    {
        _queries.Dispose();
        _meters.Dispose();
        _process.Dispose();
        _output.Dispose();
    }
}
