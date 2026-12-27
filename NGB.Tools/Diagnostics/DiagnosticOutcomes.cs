using NGB.Tools.Exceptions;

namespace NGB.Tools.Diagnostics;

internal static class DiagnosticOutcomes
{
    public const string Success = "success";
    public const string Cancelled = "cancelled";
    public const string Timeout = "timeout";
    public const string Error = "error";
    public const string Incomplete = "incomplete";
    public const string Disconnected = "disconnected";
    public const string Completed = "completed";
    public const string DeadLetter = "dead_letter";
    public const string Retry = "retry";
    public const string Acquired = "acquired";
    public const string Rejected = "rejected";
    public const string Failed = "failed";
    public const string Committed = "committed";
    public const string Replay = "replay";
    public const string Busy = "busy";
    public const string Forbidden = "forbidden";
    public const string LimitExceeded = "limit_exceeded";
    public const string VersionConflict = "version_conflict";
    public const string FingerprintConflict = "fingerprint_conflict";

    internal static string Failure(Exception error, CancellationToken ct = default)
        => error switch
        {
            NgbTimeoutException or TimeoutException => Timeout,
            OperationCanceledException when ReportDeadline.HasExpired(ct) => Timeout,
            OperationCanceledException when ct.IsCancellationRequested => Cancelled,
            OperationCanceledException { InnerException: TimeoutException } => Timeout,
            _ => Error
        };
}
