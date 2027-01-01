# Getting Started with Observability

Use Grafana to follow a request through the API, database and background
workers. Configure the hosts to export metrics, traces and structured logs
to your receiver, then [find a document action](#find-a-document-action).

The generated starter provisions Grafana with application export disabled.
The four repository examples enable export for local development.

## Local receiver

Use the ports on one row. The Grafana and Seq links open their web interfaces.
The two OTLP ports accept exports from processes running on the Docker host.

| Stack | Compose service | Grafana | Seq | OTLP HTTP | OTLP gRPC |
| --- | --- | --- | --- | --- | --- |
| Trade | `ngb.trade.grafana` | [3001](http://127.0.0.1:3001) | [5341](http://127.0.0.1:5341) | 14318 | 14317 |
| Property Management | `ngb.pm.grafana` | [3002](http://127.0.0.1:3002) | [5342](http://127.0.0.1:5342) | 24318 | 24317 |
| Agency Billing | `ngb.ab.grafana` | [3003](http://127.0.0.1:3003) | [5343](http://127.0.0.1:5343) | 34318 | 34317 |
| CRM | `ngb.crm.grafana` | [3004](http://127.0.0.1:3004) | [5344](http://127.0.0.1:5344) | 44318 | 44317 |
| Starter | `grafana` | [5190](http://127.0.0.1:5190) | [5183](http://127.0.0.1:5183) | 5191 | 5192 |

Choose the receiver for your application. For example, to debug the
Property Management hosts in an IDE, start only the sample's receiver
from the repository root.

```sh
docker compose --env-file .env.pm -f docker-compose.pm.yml config --quiet
docker compose --env-file .env.pm -f docker-compose.pm.yml up -d ngb.pm.grafana
node quality/observability/check-grafana.mjs 3002 --provisioning-only
```

Sign in with the local Grafana account from the matching `.env.trade`,
`.env.pm`, `.env.ab` or `.env.crm` file. Grafana uses its own login.
Keycloak and Seq accounts are separate.
The four demos share `GRAFANA_DEFAULT_ADMIN_NAME` and
`GRAFANA_DEFAULT_ADMIN_PASSWORD` for local use only. The check reads the
matching demo file by port. Export those variables to override it when using
a different account. The check rejects anonymous access and verifies both
directions of the Tempo and Loki links.

To run a PM host outside Compose, set the following variables in its IDE
launch configuration or export them in the terminal that starts the process.
This example keeps detailed HTTP capture off, even in Development.

```sh
export Observability__Enabled=true
export Observability__Logs__Enabled=true
export Observability__Otlp__Endpoint=http://127.0.0.1:24318
export Observability__Http__CaptureQueryString=false
export Observability__Http__CaptureRequestBody=false
```

For a [full demo](../start-here/run-locally.md), PM containers use
`http://ngb.pm.grafana:4318`. The demo files explicitly enable query and
JSON body capture. Use synthetic data. Review [HTTP diagnostics](../architecture/observability.md#http-diagnostics)
and [SQL handling](../reference/observability.md#sql-in-tempo) before changing
the workload. To run the API and its normal dependencies without Grafana,
select `ngb.pm.api` in the Compose command.

For a fresh starter, initialize its private configuration as usual. Use the
generated Grafana credentials in its private `.env`. Set
`OBSERVABILITY_ENABLED=true` and `OBSERVABILITY_LOGS_ENABLED=true` there and
recreate the application containers. Keep `http://grafana:4318` for the
container endpoint. The check script lives in the platform checkout. To check
a starter from that checkout, load only the two Grafana login variables into
the check process from the starter's private environment and pass port 5190.

### Existing Grafana volumes

Recreating a container preserves the Grafana database. The initial password
in Compose only initializes a new volume. Keep your existing login or reset
the local administrator to the configured password. For Trade, after updating
the Compose service, run the following only if you intend to replace that
password.

```sh
docker compose --env-file .env.trade -f docker-compose.trade.yml exec -T ngb.trade.grafana \
  bash -euo pipefail -c '
    export GF_PATHS_DATA=/data/grafana/data
    test -s "$GF_PATHS_DATA/grafana.db"
    printf "%s\n" "$GF_SECURITY_ADMIN_PASSWORD" |
      /otel-lgtm/grafana/bin/grafana cli --homepath /otel-lgtm/grafana \
        admin reset-admin-password --password-from-stdin
  '
```

Use the corresponding stack name for other demos. For the starter use
`docker compose exec -T grafana` with the same shell command. The CLI targets
the default administrator. Do not remove the volume to change a password.

## Check live metrics

Use `--provisioning-only` when the receiver is idle. It checks the home page,
folder, data sources and panel queries on all seven dashboards. Empty results
are allowed in this mode.

For the data check, enable metrics in the API. Open a list in the demo and
refresh it several times over one minute. Wait for the next export, then run
the command with the Grafana port of that demo.

```sh
node quality/observability/check-grafana.mjs 3002
```

The check selects an NGB instance with recent HTTP traffic. Send ordinary
application requests because `/health` probes are excluded. The overview must
return positive, finite samples for working set, request rate and HTTP P95
within five minutes. Each panel must return no series when the environment,
service or instance filter excludes every value. If the check fails, verify
the resource labels and send requests across at least two export intervals.
Error, trace and feature-specific panels can remain empty.

To check the **Document type** and **Operation** filters, perform document actions
on disposable test records across at least two export intervals. A single
action can populate the totals while the rate and duration charts remain empty.

```sh
node quality/observability/check-grafana.mjs 3002 --require-domain-filters
```

The regular traffic check selects a real document or operation label when
samples exist, then repeats the query with an impossible value. The stricter
command above requires the action total, outcome rate, all three duration
quantiles and at least one operation query with recent activity. Totals alone
cannot satisfy this check. Provisioning alone accepts empty results.

## Choose a dashboard

Under **Dashboards → NGB Platform**, start with the question you need to answer.

| Dashboard | What to inspect |
| --- | --- |
| NGB Platform Overview | Incoming and outgoing HTTP, runtime, AI and MCP calls, telemetry delivery |
| Documents & Catalogs | Recent document actions and operations, cumulative counts, catalog and lock timings |
| Database Performance | SQL spans, PostgreSQL connections, transactions and advisory locks |
| Accounting & Registers | Accounting, journal and register operations |
| Background Jobs & Work Center | Job duration, queue age, lock contention, delivery attempts and shared snapshots |
| [NGB Communications](/guides/communications#diagnose-a-queue) | Delivery queue, oldest ready delivery, provider state, outcomes, dispatch and pipeline latency, enqueue requests and maintenance |
| Reporting & Output | Report admission, execution, rendering and output |

## Find a document action

Open **NGB Platform → Documents & Catalogs**. Set the time range to when
the action ran. The date printed on the document can be different. To use
the example below, open [Documents & Catalogs in CRM](http://127.0.0.1:3004/d/ngb-documents-and-catalogs)
and select `NGB.CRM.Api` under **Service**.

1. In **Document type**, choose the registered type, for example
   `crm.activity_log` in CRM. Select `unpost` and `post` under **Action**.
   Leave **Outcome** on **All** to include failures, or select `committed`.
2. **Recent Document Actions** shows the time and duration of each sampled
   action. Click **Open trace** to inspect the full trace in Tempo with that
   span selected. Check the HTTP server span's `url.path` for the document ID.
3. **Recent Document Operations** shows individual calls, including reads,
   draft changes, posting and deletion. Use **Operation** to narrow this table
   to specific calls such as `document.post`. A single action can call several
   operations. An unset span status means no explicit status was recorded.
   Read the business result in the action's **Outcome** column.

The operations table matches a selected action or outcome through its parent
action span. A document type can also match the parent HTTP path when Action
and Outcome are both All. Clear all three filters to include standalone calls
without a matching parent. Both tables search up to 50 recent matching traces
and request up to 10 matching spans per trace.

**Action totals** counts attempts by type, action and outcome. **Operations**
counts individual calls across all document types and supports
the Operation filter. Both tables sum the latest cumulative samples from the
selected instances at the end of the time range. Each instance starts over
on restart. Unsampled calls contribute to these counters too.

The first exported sample can already be 1. The totals show that value even
when the rate chart shows zero because the next sample is still 1. The
duration histogram supports document type and action across all outcomes.

### Locate a trace without the dashboard

In **Explore → Tempo → TraceQL**, search for the action span. Both Post and
Unpost can have the same HTTP route template. The action code distinguishes them.

```text
{
  resource.service.name = "NGB.CRM.Api"
  && name = "document.action.execute"
  && span.ngb.document.type = "crm.activity_log"
  && span.ngb.document.action =~ "unpost|post"
}
```

The action span carries the type and action code. To narrow the search to
one saved document, replace `DOCUMENT_GUID` with the ID from the API path.
The displayed document number is not a dedicated trace attribute.

```text
{ resource.service.name = "NGB.CRM.Api" && span.url.path =~ "/api/documents/crm[.]activity_log/DOCUMENT_GUID/actions/(unpost|post)" }
```

In **Explore → Prometheus**, choose **Instant** to inspect the same cumulative
action counts independently of trace sampling.

```text
sum by (action_code, outcome) (
  ngb_document_action_results_total{
    service_namespace="NGB", service_name="NGB.CRM.Api",
    document_type="crm.activity_log", action_code=~"unpost|post"
  }
)
```

The [document telemetry reference](../reference/observability.md#document-actions-and-operations)
maps the trace attributes to the corresponding metric labels.

## Add a dashboard to one application

Export a dashboard as JSON with a stable UID and put it in the directory for
its stack. Use a unique application prefix such as `pm-` or `crm-`. Reserve
`ngb-` for the seven platform dashboards. Use the `prometheus` and `tempo`
data source UIDs.

| Stack | Application dashboard directory |
| --- | --- |
| PM | `docker/pm/grafana/` |
| Trade | `docker/trade/grafana/` |
| Agency Billing | `docker/ab/grafana/` |
| CRM | `docker/crm/grafana/` |
| Starter | `infrastructure/application-dashboards/` |

Recreate the Grafana service once if it was started before the new mount was
added. Grafana reads the mounted directory every 30 seconds and displays the
files under **NGB Application** once the first JSON dashboard appears.
Grafana keeps an existing folder after its last dashboard is removed.
For older installations, remove the empty folder once after confirming it
contains no dashboards, rules, subfolders or custom permissions.
Edit provisioned dashboards in their source
files. Keep dashboards you edit in Grafana in a separate writable folder.

## Inspect job and database contention

Under **Background Jobs & Work Center**, compare the two lock durations
and inspect increments, final values and notification failures. For a
contended document batch, open **Database Performance** and select
`lock.key_set`. The retries and outcomes panels separate repeated attempts
from the final result. On **NGB Platform Overview**, the MCP calls panel
groups requests by registered tool and outcome.

## Upgrade an application

Existing applications can keep their current telemetry pipeline. If your
release predates `NGB.Platform.OpenTelemetry`, follow the
[supported upgrade path](../architecture/external-app-upgrades.md#compatibility-and-supported-transitions)
first. To opt in, reference the package directly in each participating host
at the same version as the other platform packages. The starter uses
`NgbPlatformVersion` from `Directory.Build.props`. Check each host project
and add the following reference if it is missing.

```xml
<PackageReference Include="NGB.Platform.OpenTelemetry" Version="[$(NgbPlatformVersion)]" />
```

Register the provider before adding application modules.

```csharp
using NGB.OpenTelemetry;

builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
```

The optional log copy uses the NGB Serilog projection. In an API using
`NGB.Hosting.AspNetCore`, keep the existing `builder.Host.AddSerilog()` and
`app.UseSerilogRequestLogging()` calls. The standard Background Jobs and
Watchdog hosts configure request logging in their own startup extensions.
Avoid registering a second unfiltered log exporter.

Set the [host settings](../architecture/observability.md#startup-settings)
as appropriate. For a local receiver, copy the release's `docker/grafana/`
directory into `infrastructure/grafana/` and merge the Grafana service, volume,
private settings and environment mapping from a fresh starter. The CLI archive
does not contain those assets. With an existing Grafana, provision the seven JSON
files and map the `prometheus`, `tempo` and optional `loki` UIDs to your own sources.

## Follow a request

1. Open [PM Grafana](http://127.0.0.1:3002) and select the API under **NGB Platform
   Overview**. Allow two 15-second metric exports for rate calculations.
2. Post an authorized test document. In **Documents & Catalogs**, find the
   action in **Recent Document Actions** and click **Open trace**. Check
   `outcome` and, for a completed action, `execution.id`. For a new action that
   published an event, copy `event.id` from its `outbox.publish` span. A replay
   can return the earlier result without publishing another event.
3. Search for `{ name = "work_center.outbox.project" && span.event.id = "EVENT_ID" }`
   with the actual event ID. Compare attempts and follow their span links.
   The delivery attempt has its own trace ID. To find logs for the attempt,
   use that ID in Seq with `@TraceId = 'TRACE_ID'`.
4. For the PM monthly rent job, find `job.execute`, then
   `{ span.operation.code = "pm.rent.generate" }`. A continuation enqueues a
   separate job. Lease reads count page visits, including rereads at chunk
   boundaries. Compare the counts of created, skipped and failed charges per chunk.
5. **Database Performance** reports Npgsql client observations. The slow SQL
   panel lists spans over one second. For faster calls, expand the HTTP trace
   and select a PostgreSQL child span. Open **Span attributes → Database → db.query.text**
   to read the full command. The span name stays short. Placeholders such as
   `@id` and `$1` stay visible without their bound values. Inline literals and
   comments are visible to anyone with access to the trace.

## Identify an HTTP request

Open a CRM document, select **Explore → Tempo → TraceQL** and search for
server spans using the following query.

```text
{ resource.service.name = "NGB.CRM.Api" && kind = server && span.http.request.method = "GET" }
```

Open a new trace and select the server span, for example
`GET /api/documents/{documentType}/{id:guid}/editor-state`. Expand **Span
attributes** to see the actual `url.path`, the matched `http.route`, the
response status and the MVC controller and action. This GET has no request
body. To inspect a JSON body, open a trace for a POST or PUT with synthetic
data and look for `ngb.http.request.body`. To find outgoing requests,
replace `kind = server` with `kind = client` and keep the HTTP method filter.

## Inspect outbound traffic and delivery

In **NGB Platform Overview**, select the service, environment and instance.
Expand the following rows as needed.

- **Outgoing HTTP** shows calls per second, failed responses, attempts with
  no response, P50/P95/P99 latency, active requests and P95 connection wait.
  The probe panel shows failed checks separately, including external checks
  of the Web Client and Keycloak. Search Tempo for
  `{ span.url.path = "/health" }` to inspect sampled failed or slow checks.
  For failed client calls, inspect `error.type` even if no response arrived.
- **.NET Runtime** shows allocation rate, heap size, GC frequency and pause
  time, thread count and queued work. Compare those with HTTP latency.
- **Telemetry delivery** shows failed export attempts, queue drops, local
  serialization and size discards, partial rejections and time since the
  last successful transport response per signal. An idle service may have no
  recent traces or logs. Check the host's standard error for `NGB OTLP warning`
  when the metrics receiver itself is unavailable.
- **Collector · all services** shows shared OTLP intake, receiver refusals
  and failures, queue utilization, enqueue and send failures, and downstream
  exports. The application filters do not apply here. A rising queue with
  send errors warrants checking the destination before increasing capacity.
  Some error series first appear after a failure.

## Follow a trace to its logs

Open an HTTP server span in Tempo and select **Related logs**. In Loki,
expand a matching line and use the `trace_id` link to return to Tempo.
For a manual lookup in Trade, substitute the full 32-character ID copied
from the trace details, including any leading zeros.

```text
{service_name="NGB.Trade.Api"} | trace_id="TRACE_ID"
```

In Seq use `Application = 'NGB.Trade.Api' and @TraceId = 'TRACE_ID'`.
Set the same time window in both tools. A span can have no events above
the configured log threshold. A request log can also outlive its trace or
belong to an unsampled request. New log export only affects new events.
An individual SQL or commit span need not produce a log entry. Start with the
HTTP server span and copy its trace ID. A span ID identifies only one step.

## Investigate an empty dashboard

Check the service, environment, instance and time range. Check that the
corresponding signal is enabled, the process was restarted and the host uses
its own receiver port. Check the OTLP base path and protocol. In Prometheus
try `target_info{service_namespace="NGB"}`. In Tempo check the local sampling
decision and trace retention. A missing module or stale Work Center snapshot
can produce an empty result. Inspect query errors separately. See the
[reference](../reference/observability.md) for exact names and units.
