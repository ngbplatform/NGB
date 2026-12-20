namespace NGB.Tools.Diagnostics;

/// <summary>Opt-in marker for host-owned asynchronous operational measurements.</summary>
public sealed class NgbMetricsEnabled
{
    internal static NgbMetricsEnabled Instance { get; } = new();
}
