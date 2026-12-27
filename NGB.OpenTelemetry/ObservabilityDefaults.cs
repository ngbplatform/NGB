namespace NGB.OpenTelemetry;

internal static class ObservabilityDefaults
{
    public const double SamplingRatio = 1.0;
    public const int OtlpGrpcPort = 4317;
    public const int OtlpHttpPort = 4318;
    public const int RequestBodyBytes = 8 * 1024;
    public const int RequestBodyByteLimit = 64 * 1024;

    // Keep the receiver wait shorter than the metric collection interval.
    public static readonly TimeSpan ExportTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan MetricsExportInterval = TimeSpan.FromSeconds(15);

    // Bound the number of distinct attribute combinations per runtime instrument.
    public const int RuntimeMetricCardinalityLimit = 512;

    // Seconds. Preserve the existing buckets for latency queries across releases.
    // Give each SDK view its own mutable array.
    public static double[] DurationBoundaries =>
    [
        0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300
    ];
}
