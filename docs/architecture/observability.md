# Observability & Diagnostics

The API, Background Jobs and Watchdog can export metrics, traces and logs to
an OTLP receiver. Each runs its own provider. Migrator and the web client have no NGB
telemetry exporter. The business libraries use System.Diagnostics. The optional
`NGB.Platform.OpenTelemetry` package owns the SDK and the transport.

Use [Getting started](../guides/observability.md) for a local walkthrough and the
[reference](../reference/observability.md) for instrument definitions.

In the local stack a single `grafana/otel-lgtm` container runs the collector,
storage services and Grafana. The application sends metrics to Prometheus,
traces to Tempo and projected logs to Loki through the collector. Serilog
continues writing to Console and Seq independently. Grafana queries the three
local data sources. Its **Related logs** link opens Loki. In Seq, search for
the same trace ID using [the log correlation guide](../guides/observability.md#follow-a-trace-to-its-logs).

## Startup settings

The host reads .NET configuration once at startup. For environment variables
replace each colon in the .NET key with a double underscore. Compose maps the
first column into those variables. After editing a Compose environment file,
run `docker compose up -d` with the same file and project options so Compose
can recreate affected containers. Restart local .NET processes after changing
their launch settings.

| Compose | .NET key | Package default |
| --- | --- | --- |
| OBSERVABILITY_ENABLED | Observability:Enabled | false |
| OBSERVABILITY_METRICS_ENABLED | Observability:Metrics:Enabled | true |
| OBSERVABILITY_LOGS_ENABLED | Observability:Logs:Enabled | false |
| OBSERVABILITY_LOGS_MINIMUM_LEVEL | Observability:Logs:MinimumLevel | Information |
| OBSERVABILITY_TRACING_ENABLED | Observability:Tracing:Enabled | true |
| OBSERVABILITY_TRACING_SAMPLING_RATIO | Observability:Tracing:SamplingRatio | 1.0 |
| OBSERVABILITY_HTTP_CAPTURE_QUERY_STRING | Observability:Http:CaptureQueryString | true only in Development |
| OBSERVABILITY_HTTP_CAPTURE_REQUEST_BODY | Observability:Http:CaptureRequestBody | true only in Development |
| OBSERVABILITY_HTTP_MAX_REQUEST_BODY_BYTES | Observability:Http:MaxRequestBodyBytes | 8192 |
| OBSERVABILITY_OTLP_ENDPOINT | Observability:Otlp:Endpoint | `http://localhost:4318` for HTTP, `http://localhost:4317` for gRPC |
| OBSERVABILITY_OTLP_PROTOCOL | Observability:Otlp:Protocol | HttpProtobuf |

Disabled export short-circuits validation of unused settings. An enabled host
needs at least one signal. A tracing ratio must be finite and between 0 and 1,
using a decimal point. Use `HttpProtobuf` or `http/protobuf` for HTTP, or
`Grpc` for gRPC. Protocol names are case-insensitive. HTTP accepts a base URL
with a path prefix and appends `/v1/metrics`, `/v1/traces` or `/v1/logs`.
Supplying a signal suffix yourself fails validation. gRPC requires an origin
without a path prefix. When switching a demo to gRPC, change both the protocol
and the endpoint, for example `http://ngb.pm.grafana:4317` inside PM Compose.
Keep credentials, fragments and query strings out of endpoints.

The host honors `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_PROTOCOL`
before the corresponding NGB transport settings. Supply `OTEL_EXPORTER_OTLP_HEADERS`
from a secret store. `OTEL_SERVICE_NAME` overrides `service.name` in
`OTEL_RESOURCE_ATTRIBUTES`, followed by the host application name. The NGB
resource builder ignores other arbitrary attributes. Use fixed deployment
identities. Avoid signal-specific SDK overrides and additional auto-instrumentation
unless the application owns and verifies the resulting pipeline. Compose
passes only explicitly mapped settings into the containers. An `OTEL_*`
variable in the host shell or a Compose input file alone does not configure
the process inside a container.

## Ownership and data flow

Call `AddNgbOpenTelemetry` once before registering the NGB host modules. Repeating
it with the same service collection is safe. An application that already owns
its providers can subscribe using `AddNgbSources()` and `AddNgbMeters()` on those
builders instead. In that case the application controls transport, retention,
sampling, sanitization and any additional instrumentation. Built-in sources are
process-wide. Run one exporting application per process.

The SDK uses the same `service.instance.id` for the three signals from a host.
It generates a new ID at startup. `service.version` comes from the entry
assembly and `ngb.platform.version` from the platform. After a restart, clear
the **Instance** filter in Grafana to include the replacement process.

A document action can publish an Outbox event in the existing transaction. The
nullable `platform_outbox_events.trace_parent` holds only W3C producer context.
Each delivery attempt starts a separate root with a link to the producer.
Missing and malformed values fall back to local sampling. The event payload,
business correlation IDs and the audit transaction keep their original roles.
Hangfire continuations carry technical metadata in job parameters.

The built-in model transports disable outgoing HTTP context propagation
at the handler. Local client spans stay available. A replacement model
transport must apply the same boundary before sending requests, including
when OTLP export is disabled. Keep the internal AI to MCP trace intact.

Independent roots use the local ratio. The server applies local policy to remote
requests. Local children inherit the parent decision. The NGB sampler skips work
inside its polling suppression scope. A root `work_center.outbox.project` or
`job.execute` consumer with one recognized producer link inherits that link's
sampling decision. A ratio of zero can therefore still
record a linked delivery of an already selected producer. Metrics cover sampled
and unsampled work. Head sampling can miss a failure.

At completion, the NGB exporter filters standalone Npgsql commands and
`transaction.begin_transaction` or `transaction.commit` spans shorter than
100 ms. The routine Npgsql timing marker `received-first-response` alone
does not keep a fast command. A parent, error status, SQLSTATE, outcome,
exception or link preserves the span subject to the metadata checks below.
Rollbacks and business operations stay visible. The filter runs
after sampling and leaves duration metrics intact.

## HTTP diagnostics

The built-in provider instruments ASP.NET Core and HttpClient once per host.
Server span names combine the HTTP method and selected route template. Client
spans use the method because the remote route template is unknown. Read the
destination and concrete path from the span attributes. The NGB Serilog
request event includes `RequestRoute` when routing succeeded. Request payloads
and concrete paths stay out of these events and metric dimensions.

The provider suppresses path, query and body capture on SignalR hub paths,
including negotiation and transport requests. The SignalR `id` parameter
can carry a connection token. The admin OIDC callback and sign-out callbacks
receive the same protection. The route registered by `MapNgbMcp` and its
subroutes are covered in both directions, including behind a path prefix.
Outbound spans keep defined transport errors
and status codes. Unrecognized error text becomes `unknown`.

For `/health` and requests marked by `BaseHttpExternalHealthCheck`, the
exporter filters routine 2xx probes under one second at span completion.
A failed or slow child can also keep the parent probe. The path check ignores
case and trailing slashes. A custom path such as `/ready` alone does not
activate this rule. The marker distinguishes Web Client and Keycloak checks
from ordinary calls to the same URLs. Errors and slow checks remain subject
to sampling. Earlier children that already completed can be absent. Probes
omit query and body capture. ASP.NET Core and clients created through
`IHttpClientFactory` mark probe duration metrics with `ngb.probe=true`,
including when tracing is disabled. Active request and connection queue
metrics cover all requests. The OTLP transport uses a separate HTTP meter.
When explicit OTLP certificate settings require the SDK transport, export
requests can appear in the HTTP client metrics.

Serilog logs successful incoming `/health` requests under one second at Debug.
At one second or longer it uses Warning for a success. Exceptions and non-2xx
statuses take precedence and produce Error. Other paths keep the default policy.
This rule applies to the Serilog request completion event. Outgoing
`IHttpClientFactory` handlers can still emit their own Information events
for checks whose spans were filtered.

The four local demos turn on query and JSON capture explicitly. Generated
applications leave both switches off. When deploying a demo outside local
development, set both switches to false in the deployment configuration.
Environment overrides take precedence over the package defaults.

Capture observes bytes consumed or sent by the application. It never forces
a request body read. With a declared content length, a byte count mismatch
suppresses the JSON field. With no declared length the observer cannot prove
that the application consumed the complete body. Treat the field as a
diagnostic sample. The configured limit must be between 1 and 65536 bytes.
The exporter omits invalid or oversized JSON, compressed requests, multipart
and binary content. It masks recognized credential fields in nested objects,
arrays and query strings. This cannot identify sensitive business data in
arbitrary text. Keep detailed capture off for unreviewed workloads. Never
put credentials in a path. Restrict access to traces even when capture is off.

## Data handling and availability

Keep receivers private. Use HTTPS and authenticated OTLP outside isolated
development networks. Do not embed tokens in URLs, snapshots, source control
or browser configuration. Restrict access to Tempo and Seq because technical
identifiers can link events. Tempo receives the full SQL text supplied by
Npgsql, including dynamic SQL, literals and comments. Bind sensitive values
as parameters. The exporter excludes parameter values supplied separately.
Business values, raw SQL, exception text, AI prompts and documents have no
place in measurement labels. Export of exemplars is disabled because the SDK
can retain dimensions removed from metrics.

The built-in exporter keeps only supported attributes on NGB spans. Use the
registered operation and stage APIs. Custom events or link attributes can
contain payloads that cannot be removed from a completed Activity. In that
case the exporter drops the affected span before queuing it. Other spans in
the same trace may still be available.

The NGB Serilog host projects structured events before sending them to
Console and Seq. It takes `Application` from the host identity and ignores
overrides from log scopes. Unknown templates use a generic event. With log
export enabled, a separate logger receives only those projected events,
retaining their timestamp and native trace and span IDs. Its minimum level
accepts Trace, Debug, Information, Warning, Error or Critical. The extra
filter can narrow what Serilog accepted. It cannot recover discarded events.
The audit trail remains independent.

The OTLP log processor queues up to 2,048 events and sends batches of up to
256. When the queue fills, copies can be lost. A failed export does not
block Seq delivery. The four demo stacks enable log export. The performance
runner keeps its original A–F metrics and tracing profiles with logs off.
The starter requires an explicit opt-in.

The receiver has no role in migrations, readiness or request processing.
Export uses the SDK's bounded background pipeline and a three-second transport
timeout. A slow or unavailable receiver can cause gaps. Loss of metrics cannot
be interpreted as zero demand. Docker can still reject the full Compose command
on a port conflict or a missing image. Start the required application services
by name to omit Grafana.

The host observes export attempts, full processor queues, serialization
failures and size discards through SDK events and meters. For OTLP HTTP
and gRPC, it reads the rejected count from partial acknowledgements without
logging the response text or retrying the accepted portion of the batch.
It reports new failures and drops per signal to stderr
at most once a minute. The warning contains counts and a timestamp, without
collector URLs or error messages. It bypasses the log exporter so an outage
cannot produce a loop of new OTLP log events. These observations are
process-wide. Keep a single NGB provider per process.

## Development storage

The local `grafana/otel-lgtm` container stores data under `/data` in
one volume per stack. Prometheus is configured for seven days or 1 GB of
blocks, whichever expires first. The WAL, active blocks and other components
can take additional space. Tempo uses 24-hour block retention with background
cleanup. There is no size cap on a burst of traces. Service graphs depend on
sampled traces. The span-metrics processor is disabled. Loki compacts TSDB
blocks with a seven-day log retention period. The OTLP resource labels are
`service_name`, `service_namespace` and `deployment_environment_name`.
Trace, span and instance IDs remain structured metadata. Retention is
asynchronous and does not limit peak disk usage.

The demo binds published ports to loopback. Grafana requires its own local
login, with anonymous access and public registration disabled. Grafana
credentials protect the UI and its query API. Tempo and Loki HTTP and gRPC
listeners bind to loopback inside the container. OTLP ingestion has a separate
trust boundary. Use a private, authenticated receiver, TLS, unique credentials
and an appropriate storage policy for production. The shared demo password
is public and must stay confined to local development.

To reset local telemetry, stop and remove only the service for that stack.
Inspect the volume and confirm that its data is disposable before removing that
specific volume. This also clears locally edited Grafana settings. Avoid a
stack-wide volume reset. Keep PostgreSQL, Seq, MinIO and audit storage intact.
