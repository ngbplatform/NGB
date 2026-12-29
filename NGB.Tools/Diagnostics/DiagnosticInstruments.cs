namespace NGB.Tools.Diagnostics;

/// <summary>Metric names and time units consumed by collectors and dashboards.</summary>
internal static class DiagnosticInstruments
{
    public const string PlatformPrefix = "ngb.";
    public const string Seconds = "s";
    public const string Milliseconds = "ms";
    public const string Bytes = "By";

    public const string AiAssistantDuration = PlatformPrefix + "ai_assistant.duration";
    public const string AiAssistantRejections = PlatformPrefix + "ai_assistant.rejections";
    public const string AiAssistantRequests = PlatformPrefix + "ai_assistant.requests";
    public const string AiAssistantTokens = PlatformPrefix + "ai_assistant.tokens";

    public const string ApplicationOperationDuration = PlatformPrefix + "application.operation.duration";

    public const string CommunicationsActive = PlatformPrefix + "communications.active";
    public const string CommunicationsCleanup = PlatformPrefix + "communications.cleanup";
    public const string CommunicationsDuration = PlatformPrefix + "communications.duration";
    public const string CommunicationsEnqueued = PlatformPrefix + "communications.enqueued";
    public const string CommunicationsOldest = PlatformPrefix + "communications.oldest";
    public const string CommunicationsOutcomes = PlatformPrefix + "communications.outcomes";
    public const string CommunicationsProvider = PlatformPrefix + "communications.provider";
    public const string CommunicationsQueue = PlatformPrefix + "communications.queue";
    public const string CommunicationsSkipped = PlatformPrefix + "communications.skipped";
    public const string CommunicationsStageDuration = PlatformPrefix + "communications.stage.duration";
    public const string CommunicationsWorkbookSize = PlatformPrefix + "communications.workbook.size";

    public const string DocumentActionConcurrencyConflicts = PlatformPrefix + "document_action.concurrency_conflicts";
    public const string DocumentActionDuration = PlatformPrefix + "document_action.duration";
    public const string DocumentActionExecutions = PlatformPrefix + "document_action.executions";
    public const string DocumentActionFailures = PlatformPrefix + "document_action.failures";
    public const string DocumentActionResults = PlatformPrefix + "document_action.results";

    public const string JobDuration = PlatformPrefix + "job.duration";
    public const string JobQueueAge = PlatformPrefix + "job.queue.age";
    public const string JobIncrements = PlatformPrefix + "job.increments";
    public const string JobValues = PlatformPrefix + "job.values";
    public const string JobNotificationFailures = PlatformPrefix + "job.notification.failures";
    public const string LockRetries = PlatformPrefix + "lock.retries";

    public const string McpCalls = PlatformPrefix + "mcp.calls";
    public const string McpDuration = PlatformPrefix + "mcp.duration";

    public const string OperationDuration = PlatformPrefix + "operation.duration";

    public const string OutboxDeliveryAge = PlatformPrefix + "outbox.delivery.age";
    public const string OutboxDeliveryDuration = PlatformPrefix + "outbox.delivery.duration";
    public const string OutboxFailed = PlatformPrefix + "outbox.failed";
    public const string OutboxFailures = PlatformPrefix + "outbox.failures";
    public const string OutboxOldestAge = PlatformPrefix + "outbox.oldest_age";
    public const string OutboxPending = PlatformPrefix + "outbox.pending";
    public const string OutboxProcessed = PlatformPrefix + "outbox.processed";

    public const string ReportAdmissionActive = PlatformPrefix + "report.admission.active";
    public const string ReportAdmissionDuration = PlatformPrefix + "report.admission.duration";
    public const string ReportAdmissionQueued = PlatformPrefix + "report.admission.queued";
    public const string ReportAdmissionRequests = PlatformPrefix + "report.admission.requests";
    public const string ReportExecutionDuration = PlatformPrefix + "report.execution.duration";

    public const string TransactionEffects = PlatformPrefix + "transaction.effects";

    public const string WorkCenterNotificationsCreated = PlatformPrefix + "work_center.notifications_created";
    public const string WorkCenterPolicyDuration = PlatformPrefix + "work_center.policy_duration";
    public const string WorkCenterQueryDuration = PlatformPrefix + "work_center.query_duration";
    public const string WorkCenterSnapshotAge = PlatformPrefix + "work_center.snapshot.age";
    public const string WorkCenterSnapshotTimestamp = PlatformPrefix + "work_center.snapshot.timestamp";
    public const string WorkCenterTasksOpen = PlatformPrefix + "work_center.tasks_open";
    public const string WorkCenterTasksOverdue = PlatformPrefix + "work_center.tasks_overdue";
}
