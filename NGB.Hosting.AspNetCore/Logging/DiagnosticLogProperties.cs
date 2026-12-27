namespace NGB.Hosting.AspNetCore.Logging;

/// <summary>Structured Serilog fields retained by the diagnostic projection.</summary>
internal static class DiagnosticLogProperties
{
    public const string SourceContext = "SourceContext";
    public const string EventCode = "EventCode";
    public const string ExceptionType = "ExceptionType";

    public const string DocumentId = "DocumentId";
    public const string UserId = "UserId";
    public const string EventId = "EventId";
    public const string RunId = "RunId";
    public const string ExecutionId = "ExecutionId";
    public const string CorrelationId = "CorrelationId";
    public const string CausationId = "CausationId";
    public const string TaskId = "TaskId";
    public const string CatalogItemId = "CatalogItemId";

    public const string RequestId = "RequestId";
    public const string ConnectionId = "ConnectionId";
    public const string JobId = "JobId";
    public const string RequestMethod = "RequestMethod";
    public const string RequestRoute = "RequestRoute";
    public const string Outcome = "Outcome";

    public const string StatusCode = "StatusCode";
    public const string Attempt = "Attempt";
    public const string DurationMs = "DurationMs";
    public const string Elapsed = "Elapsed";
    public const string ThreadId = "ThreadId";

    public const string LeaseCount = "LeaseCount";
    public const string CandidateCount = "CandidateCount";
    public const string CreatedCount = "CreatedCount";
    public const string SkippedExistingCount = "SkippedExistingCount";
    public const string CleanedUpDraftCount = "CleanedUpDraftCount";
    public const string FailedCount = "FailedCount";
}
