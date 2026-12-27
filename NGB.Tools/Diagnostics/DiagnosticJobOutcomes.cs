namespace NGB.Tools.Diagnostics;

/// <summary>Job summaries preserve the case of PlatformJobRunOutcome in Serilog and Hangfire.</summary>
internal static class DiagnosticJobOutcomes
{
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
    public const string SkippedOverlap = "SkippedOverlap";
    public const string SkippedNoImplementation = "SkippedNoImplementation";

    public static bool IsKnown(object value)
        => value is Succeeded or Failed or Cancelled or SkippedOverlap or SkippedNoImplementation;
}
