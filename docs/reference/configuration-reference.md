---
title: Configuration reference
description: Concrete configuration keys, environment variables, and precedence rules for NGB local and containerized environments.
---

# Configuration reference

<div class="doc-badge-row">
  <span class="doc-badge doc-badge--verified">Verified</span>
  <span class="doc-badge doc-badge--inferred">Operational guidance</span>
</div>

Configure each host with the settings it needs. Platform services read .NET
configuration keys. The starter and sample applications map their own Compose
variables to those keys. Ports, realm names, credentials and application job
schedules belong to the deployment.

## Configuration shape

1. Use `appsettings*.json` for structured defaults in the API, Jobs and Watchdog.
2. Override host keys with environment variables. For example,
   `FeatureManagement__Communications` maps to `FeatureManagement:Communications`.
3. With Compose, set substitution values in the application's environment file
   and map them into each service. A process launched directly from an IDE
   does not automatically load that file.
4. Pass public web settings through Vite. Keep secrets in server-side configuration.

For the [Migrator CLI](#migrator-cli), explicit flags take precedence over the
supported environment fallbacks.

## Compose environment variables

The generated starter uses `compose.yaml` and `.env`. Repository examples
use one Compose file and environment file per application. The following
table illustrates the groups with `docker-compose.pm.yml` and `.env.pm`
from Property Management. Use your application's mapping for prefixed keys.

| Group | Example keys| Group | Example keys | What they control |
|---|---|---|
| Build and certificates | `BUILD_CONFIGURATION`, `ASPNET_CERT_PASS`, `ASPNET_CERT_PATH` | Container build mode and HTTPS certificate mounting |
| Host ports | `PM_API_HTTP_PORT`, `PM_API_HTTPS_PORT`, `PM_BACKGROUNDJOBS_HTTPS_PORT`, `PM_WATCHDOG_HTTPS_PORT`, `PM_WEB_HTTP_PORT` | Published local ports for PM hosts |
| Seq | `SEQ_IMAGE_TAG`, `SEQ_HTTP_HOST_PORT`, `SEQ_URL`, `SEQ_API_KEY` | Seq container settings and Serilog ingestion URL |
| Grafana | `GRAFANA_IMAGE_TAG`, `GRAFANA_HTTP_HOST_PORT`, `GRAFANA_DEFAULT_ADMIN_NAME`, `GRAFANA_DEFAULT_ADMIN_PASSWORD` | Local receiver image, UI port and initial administrator on a new volume |
| OTLP | `GRAFANA_OTLP_HTTP_HOST_PORT`, `GRAFANA_OTLP_GRPC_HOST_PORT`, `OBSERVABILITY_OTLP_ENDPOINT`, `OBSERVABILITY_OTLP_PROTOCOL` | Published collector ports and the endpoint used by application containers |
| Signals | `OBSERVABILITY_ENABLED`, `OBSERVABILITY_METRICS_ENABLED`, `OBSERVABILITY_TRACING_ENABLED`, `OBSERVABILITY_TRACING_SAMPLING_RATIO`, `OBSERVABILITY_LOGS_ENABLED`, `OBSERVABILITY_LOGS_MINIMUM_LEVEL` | Host export, sampling and the extra log copy sent to Loki |
| HTTP diagnostics | `OBSERVABILITY_HTTP_CAPTURE_QUERY_STRING`, `OBSERVABILITY_HTTP_CAPTURE_REQUEST_BODY`, `OBSERVABILITY_HTTP_MAX_REQUEST_BODY_BYTES` | Optional trace fields and JSON capture limit |
| PostgreSQL | `POSTGRES_HOST_PORT`, `POSTGRES_ADMIN_USER`, `PM_DB_NAME`, `PM_DB_USER`, `PM_DB_PASSWORD` | Database server, admin, and app-database credentials |
| Demo bootstrap | `PM_DEMO_SEED_ENABLED`, `PM_DEMO_DATASET`, `PM_DEMO_SEED_FROM`, `PM_DEMO_SEED_TO` | Local demo seeding behavior for PM |
| Keycloak | `KEYCLOAK_PUBLIC_URL`, `KEYCLOAK_REALM`, `KEYCLOAK_PM_API_CLIENT_ID`, `KEYCLOAK_PM_WEB_CLIENT_ID` | Realm, client ids, admin bootstrap, and public URLs |
| Content features | `FEATURE_ATTACHMENTS`, `FEATURE_NOTES`, `ATTACHMENTS_UPLOAD_EXPIRATION_ENABLED` | API feature availability and database-only expiration of pending uploads |
| Communications | `FEATURE_COMMUNICATIONS`, `MINIO_COMMUNICATIONS_BUCKET`, `COMMUNICATIONS_*` | [Outbound delivery, SMTP, job alerts and retention](/reference/communications#environment-defaults) |
| MCP | `FEATURE_MCP`, `MCP_ALLOW_LOCALHOST_HTTP`, optional `PM_API_PUBLIC_URL` | MCP availability, local HTTP opt-in and the shared public API base URL |
| MinIO | `MINIO_IMAGE_REPOSITORY`, `MINIO_IMAGE_TAG`, `MINIO_IMAGE_DIGEST`, `MINIO_BUCKET`, `MINIO_INTERNAL_ENDPOINT`, `MINIO_PUBLIC_ENDPOINT`, `MINIO_CORS_ORIGINS` | Local storage image, bucket, service/browser endpoints and permitted browser origins |
| Supporting tools | `PGADMIN_HTTP_HOST_PORT`, `PGADMIN_DEFAULT_EMAIL` | Optional local support tools |

## Observability in API, Background Jobs and Watchdog

Set `Observability:Enabled` and configure `Observability:Otlp:Endpoint` for
each exporting host. Use the receiver's internal address from a container and
its published address from a local process.

For example, Property Management containers send HTTP/protobuf to
`http://ngb.pm.grafana:4318`. An IDE-launched host can use
`Observability__Otlp__Endpoint=http://127.0.0.1:24318` and
`Observability__Enabled=true`. The sample Grafana UI listens on port 3002.

The four demos enable all three signals and detailed HTTP capture. A new
starter leaves export and detailed capture disabled. See the
[settings and precedence table](../architecture/observability.md#startup-settings)
and [ports for each stack](../guides/observability.md#local-receiver).

## API host

Use the database and identity settings for the API's own environment. Set
public links to addresses reachable from the user's browser.

| Key | Meaning |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | Application database connection |
| `KeycloakSettings:Issuer` | Expected JWT issuer for the realm |
| `KeycloakSettings:ClientIds[]` | Client identifiers accepted by the shared bearer validator through `aud`, `azp` or `client_id` |
| `KeycloakSettings:RequireHttpsMetadata` | HTTPS requirement for identity metadata |
| `ExternalLinksSettings:HealthUiUrl` | Watchdog UI link |
| `ExternalLinksSettings:BackgroundJobsUiUrl` | Hangfire dashboard link |
| `ASPNETCORE_ENVIRONMENT` | ASP.NET Core environment name |
| `ASPNETCORE_URLS`, `ASPNETCORE_HTTPS_PORTS` | Host addresses and HTTPS ports |
| `ASPNETCORE_Kestrel__Certificates__Default__Path`, `ASPNETCORE_Kestrel__Certificates__Default__Password` | File and password for the default Kestrel certificate |
| `Serilog__WriteTo__1__Args__serverUrl` | Seq URL when the second configured sink is Seq |

### Example API settings for Property Management

| Setting | Example value |
|---|---|
| `ConnectionStrings:DefaultConnection` | substituted from `.env.pm` / Compose |
| `KeycloakSettings:Issuer` | `${KEYCLOAK_PUBLIC_URL}/realms/${KEYCLOAK_REALM}` |
| `KeycloakSettings:ClientIds[]` | `ngb-pm-api`, `ngb-pm-web-client`, `ngb-tester` |
| `ExternalLinksSettings:HealthUiUrl` | `https://localhost:7075/health-ui` |
| `ExternalLinksSettings:BackgroundJobsUiUrl` | `https://localhost:7074/hangfire` |

### Attachments, Notes and feature flags

The same keys are used by all four API hosts. Environment-variable equivalents use double underscores, for example `FeatureManagement__Attachments` and `Attachments__MinIO__Bucket`.

| API key | Compose `.env` key | Meaning |
|---|---|---|
| `FeatureManagement:Attachments` | `FEATURE_ATTACHMENTS` | Enable attachment operations; defaults to `false` |
| `FeatureManagement:Notes` | `FEATURE_NOTES` | Enable notes independently of storage; defaults to `false` |
| `FeatureManagement:Communications` | `FEATURE_COMMUNICATIONS` | Enable outbound communications in API and Jobs. Defaults to `false`. |
| `FeatureManagement:Mcp` | `FEATURE_MCP` | Enable the MCP endpoint and OAuth metadata at API startup; defaults to `false` |
| `FeatureManagement:AiAssistant` | `FEATURE_AI_ASSISTANT` | Enable the shared assistant panel and API; defaults to `false` and requires MCP |
| `Mcp:AllowLocalhostHttp` | `MCP_ALLOW_LOCALHOST_HTTP` | Permit HTTP for loopback and reserved `*.localhost` hosts during local development; defaults to `false` |
| `Ngb:Hosting:PublicApiUrl` | `API_PUBLIC_URL` in the starter | Public API base URL. MCP appends its mapped route. |
| `Attachments:UploadExpirationEnabled` | `ATTACHMENTS_UPLOAD_EXPIRATION_ENABLED` | Keep pending upload expiration active when Attachments is disabled; defaults to `false` |
| `Attachments:MinIO:InternalEndpoint` | `MINIO_INTERNAL_ENDPOINT` | S3 endpoint reached by the API for verification and server-side copy |
| `Attachments:MinIO:PublicEndpoint` | `MINIO_PUBLIC_ENDPOINT` | Browser-reachable S3 endpoint used to sign upload/download URLs |
| `Attachments:MinIO:Bucket` | `MINIO_BUCKET` | Private attachment bucket for this vertical |
| `Attachments:MinIO:AccessKey` | `MINIO_APP_ACCESS_KEY` | Application storage account, separate from the MinIO root account |
| `Attachments:MinIO:SecretKey` | `MINIO_APP_SECRET_KEY` | Application storage secret |
| `Attachments:MinIO:AllowInsecureHttp` | `MINIO_ALLOW_INSECURE_HTTP` | Local-development HTTP opt-in; defaults to `false` |

In the sample stacks, Compose supplies MinIO credentials and enables
Attachments, Notes and upload expiration. An IDE launch needs equivalent
environment variables or .NET User Secrets.

Use the public HTTPS API URL in production and leave localhost HTTP
disabled. The repository examples allow localhost HTTP for development and
map the optional URL override from `PM_API_PUBLIC_URL`, `TRADE_API_PUBLIC_URL`,
`AB_API_PUBLIC_URL` or `CRM_API_PUBLIC_URL`.

MCP uses the existing API JWT bearer scheme (`Mcp:AuthenticationScheme`, default `Bearer`) and its configured issuer/audience/client validation. Clients send the current user's API access token in the `Authorization: Bearer <access_token>` header. No separate Keycloak client or MCP audience mapper is needed for that token. `Mcp:Audience` is obsolete and rejected; remove it. The canonical MCP resource URL describes the endpoint, not an additional token audience. See the [MCP setup guide](/guides/mcp-server#authentication-and-client-connection).

Feature state is fixed at API startup. After changing `.env`, recreate the API container with `docker compose ... up -d`; restarting an existing container does not replace its environment. Reload the browser after updating all replicas. Administrator permissions do not override a disabled feature.

Upload expiration runs inside the API host. It changes database metadata and writes AuditLog events without deleting MinIO objects. The Attachments feature requires object storage. Communications can independently use the same MinIO connection with a separate private bucket. The provided full Compose stacks start storage even when both features are disabled.

See [Feature Flags](/architecture/feature-flags) for rollout and registration, and [Attachments & Notes configuration](/architecture/attachments-and-notes#configuration) for all limits, lifetimes, storage requirements and production configuration.

### AI Assistant

Register a provider when composing your API host. Each adapter reads its own
configuration section. The starter and sample hosts use Ollama. The following
keys apply to that registration.

| API key | Compose `.env` key | Default / meaning |
|---|---|---|
| `AiAssistant:Ollama:Endpoint` | `AI_OLLAMA_ENDPOINT` | Adapter default `http://localhost:11434`; Compose uses `http://host.docker.internal:11434` |
| `AiAssistant:Ollama:AllowInsecureHttp` | `AI_OLLAMA_ALLOW_INSECURE_HTTP` | `false`; local `.env` files explicitly permit the HTTP API-to-host connection |
| `AiAssistant:Ollama:Model` | `AI_OLLAMA_MODEL` | `qwen3.5:9b` |
| `AiAssistant:Ollama:ContextLength` | `AI_OLLAMA_CONTEXT_LENGTH` | `32768` tokens |
| `AiAssistant:McpLoopbackPort` | Set directly in Compose | Unset by default; local Compose sets `443` for the API's internal MCP connection |
| `AiAssistant:TrustDevelopmentServerCertificate` | Set directly in Compose | `false`; local Compose opts into trusting only the configured Kestrel certificate in Development |

The remaining `AiAssistant` settings control request, tool, context and output
budgets; see the complete [limits table](/guides/ai-assistant#limits-and-deployment).
Use double underscores in API environment variables, for example
`AiAssistant__MaxToolCalls` and `AiAssistant__MaxOutputTokens`. Compose `.env`
entries only reach a container when the service's `environment` section maps them.

Provider sections are `AiAssistant:OpenAI` (`Endpoint`, `Model`, `ApiKey`),
`AiAssistant:Anthropic` (`Model`, `ApiKey`) and `AiAssistant:Bedrock` (`Region`,
`Model`). Bedrock credentials use the AWS SDK credential chain. Keep all provider
credentials on the server. See [provider composition](/guides/ai-assistant#api-composition-and-providers)
and [package updates and troubleshooting](/guides/ai-assistant#update-ui-and-api-together).

### Reporting

`NGB.Api/DependencyInjection.cs` binds the report request budget and cursor protection settings:

| Key | Default | Meaning |
|---|---|---|
| `Reporting:Requests:ConcurrentPages` | `12` | Concurrent interactive report requests per API instance |
| `Reporting:Requests:ConcurrentDownloads` | `2` | Concurrent report downloads per API instance |
| `Reporting:Requests:QueuedDownloads` | `4` | Maximum pending downloads per instance; `0` disables waiting |
| `Reporting:Requests:DownloadQueueTimeoutSeconds` | `3` | Maximum FIFO queue wait before report preparation; must be positive |
| `Reporting:Requests:PageTimeoutSeconds` | `30` | Interactive request deadline |
| `Reporting:Requests:DownloadTimeoutSeconds` | `300` | Download execution deadline after admission |
| `Reporting:Cursor:SigningKey` | Ephemeral process key | Base64 of at least 32 random bytes; share across replicas and restarts to preserve cursor validity |

Environment-variable equivalents use double underscores, for example
`Reporting__Requests__ConcurrentDownloads` and `Reporting__Cursor__SigningKey`.
A full download queue or expired queue wait returns HTTP 429 with `Retry-After: 3`.
Queued downloads do not start report preparation or open report read sessions. Page admission
remains immediate. Align the combined queue wait and execution deadline with proxy and client
timeouts. See
[Report Browsing and Direct Downloads](/architecture/report-execution-results).

## Background Jobs host

The Jobs host combines database and authentication settings with the
[platform scheduler settings](/reference/background-job-catalog#host-level-scheduler-settings).
The application supplies its own recurring schedules.

| Key | Meaning |
|---|---|
| `ConnectionStrings:DefaultConnection` | Application database connection |
| `KeycloakSettings:Issuer` | Authentication issuer for the host |
| `KeycloakSettings:ClientIds[]` | Allowed background-jobs client ids |
| `BackgroundJobs:Enabled` | Enable recurring schedules from the configured catalog |
| `BackgroundJobs:DefaultTimeZoneId` | Default time zone for job evaluation |
| `BackgroundJobs:NightlyCron` | Fallback cron for eligible jobs without an explicit schedule |
| `BackgroundJobs:Jobs.<job-id>.Cron` | Per-job cron expression |
| `BackgroundJobs:Jobs.<job-id>.Enabled` | Per-job enable switch |
| `BackgroundJobs:Jobs.<job-id>.TimeZoneId` | Per-job time zone override |

### Example schedules for Property Management

| Job id | Cron | Enabled | Time zone |
|---|---|---|---|
| `accounting.operations.stuck_monitor` | `*/5 * * * *` | `true` | `UTC` |
| `accounting.general_journal_entry.auto_reverse.post_due` | `*/15 * * * *` | `true` | `UTC` |
| `pm.rent_charge.generate_monthly` | `0 5 * * *` | `true` | `UTC` |

## Watchdog host

Watchdog collects health results from the endpoints configured by the application.
Use addresses reachable from the Watchdog process.

| Key | Meaning |
|---|---|
| `WebClient` | Browser-facing web URL used by Watchdog |
| `KeycloakSettings:Issuer` | Authentication issuer |
| `KeycloakSettings:ClientIds[]` | Allowed watchdog client ids |
| `HealthChecksUI:HealthChecks[].Name` | Display name of a monitored target |
| `HealthChecksUI:HealthChecks[].Uri` | Health endpoint URI for a monitored target |

### Example health targets for Property Management

| Name | URI |
|---|---|
| `Watchdog` | `https://ngb.pm.watchdog/health` |
| `API` | `https://ngb.pm.api/health` |
| `Background Jobs` | `https://ngb.pm.backgroundjobs/health` |

## Web client (`Vite`)

Configure public API and identity URLs for the browser. Values shipped to
the web client are visible to users. The example values below come from
the Property Management development setup.

| Key | Meaning | Example |
|---|---|---|
| `VITE_API_BASE_URL` | API base URL for the SPA | `https://localhost:7071` |
| `VITE_KEYCLOAK_URL` | Keycloak server URL | `http://pm-keycloak.localhost:7012` |
| `VITE_KEYCLOAK_REALM` | Keycloak realm name | `ngb-demo` |
| `VITE_KEYCLOAK_CLIENT_ID` | Web client id | `ngb-pm-web-client` |
| `VITE_BACKGROUND_JOB_URL` | Background-jobs dashboard URL | `https://localhost:7074/hangfire` |
| `VITE_WATCHDOG_URL` | Watchdog UI URL | `https://localhost:7075/health-ui` |

The Compose-based PM web service also injects:

- `VITE_KEYCLOAK_ROLE_ADMIN`
- `VITE_KEYCLOAK_REDIRECT_URL`
- `VITE_KEYCLOAK_POST_LOGOUT_REDIRECT_URL`

## Migrator CLI

The shared migrator runner supports both command-line flags and environment-variable fallbacks.

| Input | Meaning |
|---|---|
| `--connection "<connStr>"` | Primary application connection string |
| `NGB_CONNECTION_STRING` | Environment-variable fallback for `--connection` |
| `--schema-lock-mode` (`wait`, `try` or `skip`) | Schema lock behavior |
| `NGB_SCHEMA_LOCK_MODE` | Environment-variable fallback for lock mode |
| `--schema-lock-wait-seconds <N>` | Explicit schema lock wait |
| `NGB_SCHEMA_LOCK_WAIT_SECONDS` | Environment-variable fallback for lock wait |
| `--application-name <name>` | Explicit migrator application name |
| `NGB_APPLICATION_NAME` | Environment-variable fallback for application name |
| `--k8s` | Enables Kubernetes-oriented defaults |
| `NGB_K8S_MODE=true` | Environment-variable fallback for Kubernetes mode |

## Practical rules

- Keep application settings in structured host sections such as `ConnectionStrings`, `KeycloakSettings`, `ExternalLinksSettings`, and `BackgroundJobs`.
- Keep local ports, image versions, and bootstrap credentials in vertical `.env` files consumed by Docker Compose.
- Prefer environment-variable injection for secrets and deployment overrides instead of editing checked-in `appsettings*.json`.
- Keep UI runtime settings under explicit `VITE_*` keys rather than duplicating host config sections in the SPA.

## Related pages

- [Feature Flags](/architecture/feature-flags)
- [Attachments & Notes](/architecture/attachments-and-notes)
- [Manual local runbook](/start-here/manual-local-runbook)
- [Security and SSO](/platform/security-and-sso)
- [Migrator CLI](/reference/migrator-cli)

## Outbound communications

When enabling delivery, run the MinIO initializer and recreate both API and Jobs
with matching settings. Supply SMTP credentials to Jobs only. See the
[deployment steps](/guides/communications#configure-and-deploy) and
[configuration defaults](/reference/communications#environment-defaults).
