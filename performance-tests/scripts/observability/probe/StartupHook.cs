using System.Diagnostics;

// Identical polling in every host, including 3.5.0 and disabled export.
// No ActivityListener, MeterListener or forced collections.
internal static class StartupHook
{
    private static Timer _timer;

    public static void Initialize()
    {
        _timer = new Timer(Sample, null, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    private static void Sample(object state)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var values = new long[]
            {
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                GC.GetTotalAllocatedBytes(),
                GC.GetTotalMemory(false),
                GC.CollectionCount(0),
                GC.CollectionCount(1),
                GC.CollectionCount(2),
                process.WorkingSet64,
                process.TotalProcessorTime.Ticks
            };

            File.WriteAllText("/tmp/ngb-gc.tmp", "[" + string.Join(",", values) + "]");
            File.Move("/tmp/ngb-gc.tmp", "/tmp/ngb-gc.json", true);
        }
        catch (IOException)
        {
            // The benchmark checks sampling completeness outside the application.
        }
    }
}
