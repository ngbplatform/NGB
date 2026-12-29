using System.Diagnostics;
using System.Text.Json;

namespace NGB.Performance.Communications;

internal sealed class Timings
{
    private readonly List<double> _samples = [];

    public async Task MeasureAsync(Func<Task> action)
    {
        var started = Stopwatch.GetTimestamp();
        await action();
        _samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    public double Save(string directory, string name)
    {
        if (_samples.Count == 0)
            throw new InvalidOperationException($"No samples for {name}.");

        _samples.Sort();
        double Percentile(double p) => _samples[(int)Math.Ceiling(p * _samples.Count) - 1];
        var report = new
        {
            count = _samples.Count,
            p50Ms = Percentile(0.50),
            p95Ms = Percentile(0.95),
            p99Ms = Percentile(0.99),
            maxMs = _samples[^1]
        };
        var json = JsonSerializer.Serialize(report);
        File.WriteAllText(Path.Combine(directory, name + ".json"), json);
        Console.WriteLine($"{name} {json}");
        return report.p95Ms;
    }

    public static async Task RunControlAsync(string directory, string name, Func<Task> action)
    {
        var control = new Timings();
        for (var i = 0; i < 3; i++)
            await action();

        for (var i = 0; i < 100; i++)
            await control.MeasureAsync(action);

        control.Save(directory, name + "-control");
    }
}
