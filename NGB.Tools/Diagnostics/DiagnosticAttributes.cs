namespace NGB.Tools.Diagnostics;

/// <summary>Stable keys for NGB span attributes and metric tags.</summary>
internal static class DiagnosticAttributes
{
    public const string CommunicationChannel = "communications.channel";
    public const string OperationCode = "operation.code";
    public const string StageCode = "stage.code";
    public const string Outcome = "outcome";
    public const string DocumentType = "ngb.document.type";
    public const string DocumentAction = "ngb.document.action";
    public const string TemplateKind = "template.kind";
    public const string PolicyType = "policy.type";
    public const string ToolName = "mcp.tool.name";
    public const string LockCategory = "lock.category";

    public const string DocumentId = "document.id";
    public const string ExecutionId = "execution.id";
    public const string CorrelationId = "correlation.id";
    public const string EventId = "event.id";
    public const string RunId = "run.id";
    public const string HangfireJobId = "hangfire.job.id";

    public const string ItemCount = "item.count";
    public const string SuccessCount = "success.count";
    public const string FailureCount = "failure.count";
    public const string SkippedCount = "skipped.count";
    public const string Attempt = "attempt";

    public const string MessagingSystem = "messaging.system";
    public const string MessagingDestinationName = "messaging.destination.name";
    public const string MessagingMessageType = "messaging.message.type";

    // Only this subset is available to application-defined operations.
    public static bool IsApplicationIdentifier(string key)
        => key is DocumentId or ExecutionId or CorrelationId or EventId;

    public static bool IsApplicationCount(string key)
        => key is ItemCount or SuccessCount or FailureCount or SkippedCount;
}

/// <summary>Metric-only dimensions. These keys do not grant permission to export span attributes.</summary>
internal static class DiagnosticMetricTags
{
    public const string Channel = "channel";
    public const string State = "state";
    public const string Status = "status";
    public const string SourceKind = "source_kind";
    public const string Operation = "operation";
    public const string Stage = "stage";
    public const string JobMetric = "job.metric";
    public const string DocumentType = "document.type";
    public const string ActionCode = "action.code";
    public const string FailureKind = "failure.kind";
    public const string EventType = "event.type";
    public const string Consumer = "consumer";
    public const string QueryKind = "query.kind";
    public const string NotificationCode = "notification.code";
    public const string NotificationSeverity = "notification.severity";
    public const string ReportKind = "report.kind";
    public const string ReportCode = "report.code";
    public const string Purpose = "purpose";
    public const string Effect = "effect";
    public const string RejectionReason = "reason";
    public const string TokenDirection = "direction";
}
