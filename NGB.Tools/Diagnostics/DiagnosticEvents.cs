namespace NGB.Tools.Diagnostics;

/// <summary>Only these established templates may identify infrastructure events in projected logs.</summary>
internal static class DiagnosticEvents
{
    public const string SnapshotFailure = "Work Center snapshot refresh failed with {ExceptionType}.";
    public const string ExpirationFailure = "Attachment upload expiration failed with {ExceptionType}.";
    public const string JobLockLost = "NGB.BackgroundJobs: execution lock lost for JobId={JobId}; cancellation requested.";
    public const string JobNotificationFailure = "NGB.BackgroundJobs: notification failed for JobId={JobId} RunId={RunId} Outcome={Outcome}.";
    public const string OutboxFailure = "Work Center outbox policy failed with {ExceptionType} for event {EventId} on attempt {Attempt}.";

    public static string? CodeFor(string template)
        => template switch
        {
            SnapshotFailure => "work_center.snapshot.failed",
            ExpirationFailure => "attachments.expiration.failed",
            JobLockLost => "job.execution_lock_lost",
            JobNotificationFailure => "job.notification.failed",
            OutboxFailure => "outbox.delivery.failed",
            _ => null
        };
}
