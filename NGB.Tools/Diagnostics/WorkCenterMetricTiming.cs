namespace NGB.Tools.Diagnostics;

/// <summary>Coordinate snapshot collection by the host with expiry in the observable gauges.</summary>
internal static class WorkCenterMetricTiming
{
    private const int SnapshotLifetimeIntervals = 3;

    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan SnapshotLifetime = RefreshInterval * SnapshotLifetimeIntervals;
}
