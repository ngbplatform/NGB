# Observability Reference

Use the [architecture guide](../architecture/observability.md) for configuration
and [Getting Started](../guides/observability.md) for a request walkthrough.

## Contracts

NGB.Operations, NGB.Platform.DocumentActionsWorkCenter and NGB.Communications
are activity sources. Built-in meters include NGB.Platform, NGB.Reporting,
NGB.Communications, NGB.Mcp, NGB.AiAssistant, NGB.AiAssistant.Model,
NGB.BackgroundJobs, NGB.Operations and
NGB.Application. The optional host also subscribes to runtime, inbound and
outbound HTTP and Npgsql instrumentation. Keep one stable service name per role.
The built-in provider also uses `NGB.OTLP` for [export diagnostics](#export-diagnostics).

## Metric instruments

These are .NET instrument names. Prometheus translates dots to underscores,
adds unit suffixes where applicable and exposes counters with a `_total`
suffix. For example, `ngb.document_action.results` appears as
`ngb_document_action_results_total`.

| Instrument | Unit | Meaning |
| --- | --- | --- |
| ngb.operation.duration | s | Duration by fixed operation.code, including transaction boundaries and engine stages |
| ngb.application.operation.duration | s | Module operation.code and outcome |
| ngb.document_action.results | count | Registered document.type and action.code with a bounded outcome, including replay and committed |
| ngb.document_action.duration | ms | Dispatcher attempt time by document.type and action.code across all outcomes |
| ngb.document_action.executions | count | Successful dispatcher returns, including replays |
| ngb.document_action.concurrency_conflicts | count | Document version conflicts by type and action |
| ngb.document_action.failures | count | Failure observations by failure.kind, excluding caller cancellation |
| ngb.outbox.delivery.duration | s | Consumer and outcome per attempt |
| ngb.outbox.delivery.age | s | Elapsed time since event creation at processing |
| ngb.outbox.processed, ngb.outbox.failures | count | Completed and failed deliveries by consumer and event.type |
| ngb.outbox.pending, ngb.outbox.failed | count | Shared queue gauges from the most recent API snapshot |
| ngb.outbox.oldest_age | s | Compare to the existing 900-second threshold |
| ngb.work_center.snapshot.timestamp, ngb.work_center.snapshot.age | s | Last successful sample, in Unix seconds, and its age |
| ngb.work_center.tasks_open, ngb.work_center.tasks_overdue | count | Shared task gauges |
| ngb.work_center.policy_duration, ngb.work_center.query_duration | ms | Work Center policy execution and query times |
| ngb.work_center.notifications_created | count | Notification creation calls by registered code and severity |
| ngb.communications.enqueued | count | Deliveries queued by channel, source and operation (send or resend) |
| ngb.communications.skipped | count | Work Center recipients skipped for a missing contact |
| ngb.communications.queue | count | Shared delivery depth by channel and state (ready, deferred, processing, blocked or stale) |
| ngb.communications.oldest | s | Time since the oldest ready delivery became due, by channel |
| ngb.communications.provider | state | Gauge value 1 for the local provider's current state by channel |
| ngb.communications.active | count | Dispatch attempts in progress on this worker |
| ngb.communications.duration | s | Duration of a dispatch attempt by channel |
| ngb.communications.outcomes | count | Saved attempt results by channel and delivery status |
| ngb.communications.stage.duration | s | Preview, workbook, enqueue, attachment, provider and maintenance stage timings |
| ngb.communications.workbook.size | bytes | Size of each generated workbook |
| ngb.communications.cleanup | count | Maintenance results by outcome (pruned, removed or failed) |
| ngb.transaction.effects | count | Accounting entries and turnovers, operational and reference register write operations after PostgreSQL commit |
| ngb.report.execution.duration | s | Interactive page calls by registered report.code, purpose (main or totals) and outcome |
| ngb.job.duration, ngb.job.queue.age | s | Runner duration by outcome and wait since the latest enqueue |
| ngb.job.increments | count | Positive increments summed per run by registered job.metric, including execution_lock_lost |
| ngb.job.values | count | Histogram of final values set per run by registered job.metric |
| ngb.job.notification.failures | count | Failed attempts to notify the job observer |
| ngb.lock.retries | count | Actual PostgreSQL advisory lock retries by operation.code and lock.category |
| ngb.report.admission.duration | s | Wait by report kind and outcome |
| ngb.report.admission.requests | count | Admission decisions by kind and outcome |
| ngb.report.admission.active, ngb.report.admission.queued | count | Executing and waiting requests by kind |
| ngb.mcp.calls | count | Tool calls by registered tool name and outcome |
| ngb.ai_assistant.requests, ngb.ai_assistant.rejections | count | Admitted request outcomes and pre-admission rejections by reason |
| ngb.ai_assistant.duration, ngb.mcp.duration | s | Request or call duration by outcome |
| ngb.ai_assistant.tokens | tokens | Provider-reported input and output counts |

## Document actions and operations

The [Documents & Catalogs walkthrough](../guides/observability.md#find-a-document-action)
uses the following dimensions. A trace contains individual spans. A metric
series combines measurements from many calls.

| Field | Tempo | Prometheus |
| --- | --- | --- |
| Service | `resource.service.name` | `service_name` |
| Document type | `span.ngb.document.type` | `document_type` |
| Action | `span.ngb.document.action` | `action_code` |
| Action result | `span.outcome` | `outcome` on `ngb_document_action_results_total` |
| Execution ID | `span.execution.id` on a successful return | No label |
| Lifecycle operation | Span name, e.g. `document.unpost` | `operation_code` on `ngb_operation_duration_seconds_count` |

`document.action.execute` measures the dispatcher. Its outcomes are
`committed`, `replay`, `version_conflict`, `fingerprint_conflict`, `busy`,
`forbidden`, `rejected`, `cancelled`, `timeout` and `error`. A replay returns
an existing result. Counting only `committed` excludes replays. If resolution
fails before the dispatcher identifies the action, its metric labels default
to `unknown` and the corresponding span attributes can be absent.

The lifecycle spans include `document.create_draft`, `document.update_draft`,
`document.get_page`, `document.get_by_id`, `document.post`, `document.unpost`,
`document.repost`, `document.mark_for_deletion`, `document.unmark_for_deletion`
and `document.delete_draft`. These timings cover the individual calls. The
dispatcher and HTTP server measure wider intervals. Adding these nested
durations would count some work more than once.

**Recent Document Operations** uses trace ancestry to apply action filters.
Its cumulative **Operations** panel can only filter the selected instances
by operation code. The underlying metric has no document type, action or
outcome dimension for these calls. **Failed actions and stages** selects
error spans. **Slow operations** selects spans longer than one second.

## Work Center and Outbox

The API refreshes the optional Work Center snapshot every 30 seconds with a
10-second read timeout. Observable callbacks perform no database I/O. Queue
and task samples expire after three refresh intervals (90 seconds).
For each environment and service, Grafana selects the most recent snapshot
among the selected API instances by its measurement time. The same instance
supplies pending, failed, oldest age, open tasks and overdue tasks. If all
snapshots expire, the panels show no data. Snapshot age remains visible per instance.

No snapshot means unknown. A duration measures a call, including possible rollback.
Use a committed result or the existing business audit to confirm a write.
Concurrent health checks and metrics refreshes share a single active read.
The caller that starts it owns the scope. Cancelling a waiter leaves the
read running. If the owner is cancelled, an active waiter can retry with its
own deadline. Health checks never substitute a previous snapshot for a failed read.

## Communications

The [NGB Communications dashboard](/guides/communications#diagnose-a-queue)
shows both database and worker measurements. Use the maximum queue depth
per channel and state across workers sharing a database. Adding those samples
would count the same deliveries more than once. Inspect provider state on
each worker separately (`closed`, `open`, `half_open` or `authentication_required`).

Jobs samples the queue every 30 seconds and keeps the last successful sample
on a read failure. Before the first sample the queue gauges can read zero.
Check **Communications Delivery** alongside the gauges. A sample older than
two minutes is unhealthy. A closed provider circuit with overdue ready work
is unhealthy after 30 minutes plus the time needed to start the ready backlog
at the configured local rate. Unlimited workers receive no extra allowance.

Trace `communications.dispatch` for a worker attempt and `communications.finalize`
for the result write. A retry can produce multiple outcomes for one delivery.
Use [delivery history](/reference/communications#search-history) to confirm its
latest status.

## Locks, failures and cancellation

For PostgreSQL advisory locks, the `ngb.operation.duration` histogram uses
`lock.lock_two_int`, `lock.key_set`, `lock.finalization` and `lock.publication`.
Filter by `lock.category` and `outcome` to distinguish acquisitions, cancellations,
timeouts and errors. Each batch produces one duration. Retries exclude the
initial attempt. Lock keys and resource names are never labels.

Failed operations and stages set the span status to Error and record a bounded
`outcome` without copying the exception message into the status. A transport
timeout or `NgbTimeoutException` maps to `timeout`. On interactive report pages
the request budget can expire while the client is still connected. That case
counts as `timeout` in the execution histogram. A client cancellation counts
as `cancelled` and leaves the stage status unset.
Document actions cancelled by the caller still contribute a result and
duration sample. They do not increment the failure counter. Hangfire records
normal cancellation without an error status. Losing the execution lock still
marks the span as an error while the job cooperatively stops.
When a handler cancels itself, its stage reports `cancelled` even if the
worker is still running. A wrapped timeout marks both spans as errors and
the handler reports `timeout`. The job summary keeps its existing cancellation outcome.

## Background Jobs

With the queue histogram enabled, the Hangfire filter reads the current
state once during an Enqueued to Processing transition. It uses EnqueuedAt
from that attempt, excluding scheduled delays and earlier attempts. Missing
or unreadable state produces no sample. Reading a job's counter snapshot
does not publish it. The runner publishes registered technical measurements
once at completion. Custom keys remain local to the job summary.
The runner duration includes setup, both locks, execution, notification and
cleanup. The lock panel separates `job.lock` from `job.execution_lock`.
The final values panel divides the sum of observed values by the number
of runs reporting each value. The increments and notification failure panels
show rates per second.

## MCP and AI Assistant

MCP calls and durations carry `mcp.tool.name` from the immutable tool registry.
Unknown requests use `unknown`. Outcomes distinguish `rejected`, `forbidden`,
`limit_exceeded`, `timeout`, `cancelled`, `error` and `success`. AI records
pre-admission rejections separately from admitted requests and distinguishes
stream disconnects. The built-in OpenAI, Anthropic, Ollama and Bedrock
transports keep local HTTP spans and suppress outbound trace headers and
baggage. The internal MCP client preserves trace correlation.

An `ai.tool.call` span also classifies failures returned by a tool without
an exception. Known validation, permission and budget failures report
`rejected`, `forbidden` or `limit_exceeded`. This includes checks made by
the local adapter before sending a tool call to MCP. A timeout or an unexpected
failure marks the span as an error. Missing and unfamiliar codes fall back
to `error`. The span never includes the raw result, error message or code.

## Transaction effects

For document reference registers, one handler invocation may produce a batch.
The write stage covers the batch. The commit counter counts completed register
writes once per register, regardless of the number of rows in the batch.
Independent upserts and tombstones count only when a record is appended and
committed. Replays, empty tombstones and rolled-back transactions add no effects.

## Histogram queries

NGB double histograms in seconds use upper bounds of 0.0005, 0.001, 0.0025,
0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120 and 300.
Compute quantiles across summed bucket rates, retaining le. For a custom Grafana
panel use the Prometheus source and a query such as the following.

```text
histogram_quantile(0.95, sum by (le, operation_code) (
  rate(ngb_application_operation_duration_seconds_bucket[5m])
))
```

Provision application panels in the [stack's dashboard directory](../guides/observability.md#add-a-dashboard-to-one-application).
Both the shared and application directories are mounted read-only.
Unsampled traces have no matching Tempo result.
The **Documents & Catalogs** and **Accounting & Registers** error panels filter
by operation name. Use **NGB Platform Overview** for errors across all domains,
including shared infrastructure spans. Open a matching trace to inspect its
parent operation and the individual stages.

## Metadata and export limits

The exporter drops spans with duplicate attribute keys and clears inherited
tracestate. NGB guards inline measurement and activity callbacks so a failing
listener cannot change the result of a commit or mask an application error.
The affected telemetry can be lost.

Projected Serilog events expose a searchable `EventCode` for registered
templates only. Use `work_center.snapshot.failed`, `attachments.expiration.failed`,
`outbox.delivery.failed`, `job.execution_lock_lost` or `job.notification.failed`.
The projection keeps a validated `ExceptionType` when available. It discards
raw exception messages and ignores event codes supplied by logging scopes.

The NGB provider exports metrics every 15 seconds. Each OTLP export has a
three-second timeout. Startup validation accepts up to 128 characters for the
service name and 8,192 for the entire encoded OTLP header setting. Service
names can contain ASCII letters, digits, dots, underscores and hyphens.

Runtime, HTTP and Npgsql metric views limit each instrument to 512 distinct
attribute combinations. The SDK can report an additional overflow series.
This limit is independent of the application registry sizes below.

| Field | Maximum characters | When the limit is exceeded |
| --- | ---: | --- |
| Span route template | 256 | Omit the route and use the method as the span name, falling back to `HTTP` when the method is unavailable |
| Span code or exception type | 160 | Omit the code or drop the span if the exception event is unsafe |
| Log source | 160 | Replace the NGB source with `Application` |
| Log request or connection ID | 64 | Omit the property |
| Log job ID | 96 | Omit the property |
| Log exception type | 96 | Replace the type with `Exception` |

## SQL in Tempo

In **Database Performance**, **Slow SQL · open full statement** selects
PostgreSQL spans longer than one second. To inspect faster commands, open
their parent trace or search in **Explore → Tempo → TraceQL**.

```text
{ span.db.system.name = "postgresql" && span.db.query.text != nil }
```

On retained Npgsql spans, `db.query.text` contains the exact SQL supplied by
the driver, including whitespace, comments, literals and parameter placeholders.
The exporter excludes separately bound values. The short span name uses a
known SQL verb or `postgresql command`. The 24-character hexadecimal
`ngb.sql.fingerprint` identifies the exact command text, so changing whitespace
or an inline literal changes the fingerprint. When the driver supplies no
statement, both attributes are omitted. The standalone root filter has a
separate 100 ms threshold. See the [sampling rules](../architecture/observability.md#ownership-and-data-flow).

The bundled Tempo configuration uses `distributor.max_attribute_bytes: 0`
to disable per-attribute truncation for all spans. Transport and trace size
limits still apply. Restrict access to the collector and trace storage.

## HTTP span attributes

| Attribute | Meaning |
| --- | --- |
| `http.request.method`, `http.response.status_code` | Method and response status when available |
| `error.type` | Client failure category such as `name_resolution_error`, `connection_error`, `connection_timeout`, `secure_connection_error`, `timeout` or `cancelled`, an HTTP 4xx/5xx code or `unknown` |
| `http.route` | Matched ASP.NET Core route template, also logged as `RequestRoute` |
| `url.scheme`, `server.address`, `server.port` | Scheme and authority observed by the application |
| `url.path` | Concrete path without query or fragment |
| `url.query` | Optional query without the leading question mark, with recognized secrets masked |
| `ngb.http.controller`, `ngb.http.action` | MVC endpoint metadata, absent for minimal APIs |
| `http.request.body.size`, `http.response.body.size` | Declared lengths in bytes when known, or observed request bytes during JSON capture |
| `ngb.http.request.body` | Optional JSON object or array with recognized secrets masked |

Query capture omits the entire query if any pair lacks a name or an equals
sign, or if the encoded query exceeds 4,096 characters including the leading
`?`. The exported value excludes that leading character. Recognized sensitive
values become `[REDACTED]`.

JSON capture accepts UTF-8 objects and arrays up to 16 levels deep, including
JSON media types ending in `+json`. The byte limit applies to both the observed
input and the reserialized, masked output. With no declared length the measured
request size reflects only the bytes observed by the capture stream.
The client observes built-in byte, string and JSON content. Custom streaming
content is left alone. Recognized authentication, model, MCP and SignalR
hub paths omit the concrete path, query and body. This includes the admin
console's configured OIDC callback, `/logout-callback`, and custom routes
registered through `MapNgbMcp` such as `/integrations/assistant`. Regular query
parameters named `id` remain visible outside protected paths when query
capture is enabled. No response body, raw request headers,
cookies or authorization headers are exported by the HTTP instrumentation.

## Export diagnostics

The built-in provider adds the following metrics to the `NGB.OTLP` meter
when metrics are enabled. Each uses a single `signal` dimension.

| Prometheus series | Meaning |
| --- | --- |
| `ngb_otlp_export_failures_total` | Failed collector requests, including failed attempts that can be retried |
| `ngb_otlp_queue_dropped_total` | Individual spans or log records discarded by full processor queues |
| `ngb_otlp_serialization_dropped_total` | Batch items discarded when serialization failed |
| `ngb_otlp_size_dropped_total` | Items discarded by a request size limit, including oversized metric points |
| `ngb_otlp_rejected_total` | Spans, log records or data points rejected in OTLP partial responses |
| `ngb_otlp_last_success_seconds` | Unix timestamp of the last successful transport response, absent before the first success |

The signal is `traces`, `logs` or `metrics`. Metrics have no queue drop series.
Partial acceptance advances the timestamp even if some items were rejected.
A warning with zero rejections leaves the counter unchanged. The receiver
cannot confirm durable storage or downstream indexing. Check the shared
Collector queue and exporter panels for downstream failures.

## Application code

Register fixed operation and stage names once per module. Use a keyed singleton
when several modules have their own registries. Codes are lowercase ASCII with
digits, dots, underscores and hyphens, start with a letter and have at most 96
characters. A registry accepts up to 512 operation codes, 512 stage codes and
512 custom instrument names across counters and histograms combined. Custom
names require an application prefix and cannot use the reserved `ngb.` prefix.
Units accept up to 32 characters. Unknown operation or stage codes become
`unknown`. Unknown instruments are ignored.

```csharp
services.AddKeyedSingleton("inspection", (_, _) => new NgbDiagnostics(
    ["inspection.schedule"],
    ["plan"],
    new Dictionary<string, string> { ["inspection.scheduled"] = "{item}" }));
```

Import `NGB.Tools.Diagnostics`. Inject the keyed instance as `diagnostics`.
The callback marks success, cancellation, timeout or error and propagates exceptions.

```csharp
await diagnostics.ExecuteAsync("inspection.schedule", async (operation, token) =>
{
    using var stage = operation.StartStage("plan");
    await planAsync(token);
}, ct);
```

For manual scopes call `StartOperation` in a using statement, then `Complete`,
`Cancel` or `RecordException`. An unfinished scope reports `incomplete`.
The operation and stage spans use `application.operation` and `application.stage`
with `operation.code` and `stage.code`, respectively. `SetAttribute` accepts
Guid values for `document.id`, `execution.id`, `correlation.id` and `event.id`,
and long values for `item.count`, `success.count`, `failure.count` and
`skipped.count`. Other keys are ignored. These attributes stay on the span.
Keep one scope per concurrent worker. Call `IncrementCounter` only for positive increments and
`RecordMeasurement` for finite values. A custom Meter with its own stable name
must be subscribed to explicitly by an application-owned provider. Apply the
same data restrictions there.
