namespace NGB.Tools.Diagnostics;

/// <summary>Span and operation names used by the platform and by trace queries.</summary>
internal static class DiagnosticOperations
{
    public const string AccountingBalancesValidate = "accounting.balances.validate";
    public const string AccountingEntriesPersist = "accounting.entries.persist";
    public const string AccountingHandler = "accounting.handler";
    public const string AccountingPeriodLocks = "accounting.period_locks";
    public const string AccountingPost = "accounting.post";
    public const string AccountingTurnoversPersist = "accounting.turnovers.persist";

    public const string AiModelRound = "ai.model.round";
    public const string AiRequest = "ai.request";
    public const string AiToolCall = "ai.tool.call";

    public const string ApplicationOperation = "application.operation";
    public const string ApplicationStage = "application.stage";

    public const string AuditWrite = "audit.write";

    public const string CommunicationDispatch = "communications.dispatch";
    public const string CommunicationFinalize = "communications.finalize";

    public const string CatalogCreate = "catalog.create";
    public const string CatalogGetById = "catalog.get_by_id";
    public const string CatalogGetByIds = "catalog.get_by_ids";
    public const string CatalogGetHeadItemsByIds = "catalog.get_head_items_by_ids";
    public const string CatalogGetPage = "catalog.get_page";
    public const string CatalogLookup = "catalog.lookup";
    public const string CatalogLookupAcrossTypes = "catalog.lookup_across_types";
    public const string CatalogMarkForDeletion = "catalog.mark_for_deletion";
    public const string CatalogUnmarkForDeletion = "catalog.unmark_for_deletion";
    public const string CatalogUpdate = "catalog.update";

    public const string DocumentActionExecute = "document.action.execute";
    public const string DocumentActionReplayAuthorize = "document.action.replay.authorize";
    public const string DocumentCreateDraft = "document.create_draft";
    public const string DocumentDeleteDraft = "document.delete_draft";
    public const string DocumentGetById = "document.get_by_id";
    public const string DocumentGetByIdsAcrossTypes = "document.get_by_ids_across_types";
    public const string DocumentGetPage = "document.get_page";
    public const string DocumentGetRelationshipGraph = "document.get_relationship_graph";
    public const string DocumentLookupAcrossTypes = "document.lookup_across_types";
    public const string DocumentMarkForDeletion = "document.mark_for_deletion";
    public const string DocumentPost = "document.post";
    public const string DocumentPostMany = "document.post_many";
    public const string DocumentRepost = "document.repost";
    public const string DocumentUnmarkForDeletion = "document.unmark_for_deletion";
    public const string DocumentUnpost = "document.unpost";
    public const string DocumentUpdateDraft = "document.update_draft";

    public const string IdempotencyComplete = "idempotency.complete";

    public const string JobEnqueue = "job.enqueue";
    public const string JobExecute = "job.execute";
    public const string JobHandler = "job.handler";
    public const string JobLock = "job.lock";
    public const string JobExecutionLock = "job.execution_lock";

    public const string JournalApprove = "journal.approve";
    public const string JournalCreateAndPostApproved = "journal.create_and_post_approved";
    public const string JournalCreateDraft = "journal.create_draft";
    public const string JournalGetDraft = "journal.get_draft";
    public const string JournalLoadDimensionBags = "journal.load_dimension_bags";
    public const string JournalPostApproved = "journal.post_approved";
    public const string JournalReject = "journal.reject";
    public const string JournalReplaceDraftLines = "journal.replace_draft_lines";
    public const string JournalReversalPostDueSystemReversals = "journal.reversal.post_due_system_reversals";
    public const string JournalReversalProcess = "journal.reversal.process";
    public const string JournalReversePosted = "journal.reverse_posted";
    public const string JournalSubmit = "journal.submit";
    public const string JournalUpdateDraftHeader = "journal.update_draft_header";

    public const string LockDocumentAcquire = "lock.document.acquire";
    public const string LockLockTwoInt = "lock.lock_two_int";
    public const string LockKeySet = "lock.key_set";
    public const string LockFinalization = "lock.finalization";
    public const string LockPublication = "lock.publication";

    public const string McpToolCall = "mcp.tool.call";

    public const string OperationalRegisterHandler = "operational_register.handler";
    public const string OperationalRegisterWrite = "operational_register.write";

    public const string OutboxPublish = "outbox.publish";

    public const string PeriodCloseFiscalYear = "period.close_fiscal_year";
    public const string PeriodCloseMonth = "period.close_month";
    public const string PeriodReopenFiscalYear = "period.reopen_fiscal_year";
    public const string PeriodReopenMonth = "period.reopen_month";

    public const string PrintPrepare = "print.prepare";

    public const string ReferenceRegisterHandler = "reference_register.handler";
    public const string ReferenceRegisterTombstoneByDimensionSetId = "reference_register.tombstone_by_dimension_set_id";
    public const string ReferenceRegisterUpsertByDimensionSetId = "reference_register.upsert_by_dimension_set_id";
    public const string ReferenceRegisterWrite = "reference_register.write";

    public const string ReportDownloadPrepare = "report.download.prepare";
    public const string ReportDownloadResponse = "report.download.response";
    public const string ReportDownloadWrite = "report.download.write";
    public const string ReportEngineExecute = "report.engine.execute";
    public const string ReportExecute = "report.execute";
    public const string ReportPlan = "report.plan";
    public const string ReportTotals = "report.totals";

    public const string TransactionBeginTransaction = "transaction.begin_transaction";
    public const string TransactionCommit = "transaction.commit";
    public const string TransactionRollback = "transaction.rollback";

    public const string WhereUsedDatabaseRead = "where_used.database.read";
    public const string WhereUsedGet = "where_used.get";

    public const string WorkCenterCreateTask = "work_center.create_task";
    public const string WorkCenterFeedQuery = "work_center.feed.query";
    public const string WorkCenterMutate = "work_center.mutate";
    public const string WorkCenterOutboxProject = "work_center.outbox.project";
    public const string WorkCenterPolicyExecute = "work_center.policy.execute";
    public const string WorkCenterSummaryQuery = "work_center.summary.query";
}
