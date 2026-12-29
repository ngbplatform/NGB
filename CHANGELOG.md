# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project aims to follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [3.7.0] - 2026-12-29

### Added

- `NGB.Platform.Communications` and `NGB.Platform.Communications.Smtp` for outbound delivery.
- Opt-in outbound communications with business previews, private XLSX snapshots, individual delivery status and authorized resend.
- Independent Work Center delivery preferences, optional task notifications, job alerts and a TLS-only SMTP adapter. SMS, Push and Messenger use application-provided adapters.
- A Communications Delivery health check and the NGB Communications dashboard. See the [operations guide](docs/guides/communications.md).

### Changed

- Follow the [3.6.0 → 3.7.0 upgrade guide](docs/architecture/external-app-upgrades.md#migrate-360-to-370). Run the 3.7.0 Migrator before starting the matching API and Jobs. Existing In-App preferences and legacy gateway calls remain available. External channels default to disabled.

## [3.6.0] - 2026-12-27

### Added

- Optional OTLP metrics, traces and projected Serilog events for API, Background Jobs and Watchdog through `NGB.Platform.OpenTelemetry`. The four demos send logs to both Seq and Loki.
- Six provisioned Grafana dashboards with local sign-in. [Documents & Catalogs](docs/guides/observability.md#find-a-document-action) shows recent actions and operations, trace links and cumulative totals for one-off calls.
- Incoming and outgoing HTTP diagnostics, optional query and JSON capture, and Npgsql command text in Tempo. SQL includes inline literals and comments. Separately bound parameter values are excluded.
- A standalone [observability benchmark](performance-tests/docs/performance/diagnostics.md#observability-overhead) for metrics, tracing and receiver recovery.
- Outbox producer context, linked delivery attempts, application operation scopes and host-local Work Center snapshots.

### Changed

- The coordinated upgrade from 3.5.0 to 3.6.0 keeps existing applications opted out of NGB export. Run Migrator before restarting writers to add the nullable Outbox column.
- Structured host diagnostics restrict raw error details before rendering to Console or Seq.

## [3.5.0] - 2026-12-18

### Added

- Module-owned XLSX templates for document print previews and streaming report downloads. Trade includes five document layouts and three report layouts.
- A **Where used** related view for saved documents, catalog items and general journal entries. It has its own `view_where_used` permission, searchable direct references, collapsible groups and distinct record counts across all matching pages. REST and the read-only `ngb_where_used` MCP tool expose the same results.

See the [template and reference guide](docs/guides/output-templates-and-where-used.md).

## [3.4.0] - 2026-11-29

### Added

- AI Development Kit for independent applications, with versioned Codex and Claude
  Code guidance, public SDK references and neutral examples.
- `@ngbplatform/cli` delivery of the shared application CLI, plus starter backend,
  integration, frontend and browser tests.
- `doctor`, `validate`, `test`, `certify`, `ai status` and `ai sync` commands with
  explicit execution boundaries and machine-readable evidence.

### Changed

- Coordinated SDK, UI, template, CLI, Kit and private workspace versions at 3.4.0.
- FULL Certification verifies Kit artifacts, contracts, the independent application
  and upgrades. A separate AI Kit Certification runs the 24 Codex/Claude scenarios
  against the sealed candidate. The maintainer runs Backend/Frontend tests and full
  coverage independently.
- Ledger Analysis and Cash Flow reuse existing aggregates for eligible complete
  decimal-sum pivots, retaining the original SQL calculation when completeness or
  exact decimal arithmetic cannot be established. Public APIs, report results,
  continuation tokens and admission limits are preserved. These optimizations
  require updated SDK packages and no schema or application configuration change.
  Measured capacity remains specific to the tested application and dataset.

### Fixed

- Accounting refuses writes in open months before a later closed month, preserving
  downstream balances until an authorized reopening.
- Operational-register cancellation reverses unmatched effects without duplicating
  prior history; changed dates invalidate subsequent tracked projection months.
- Draft saves advance the version used by subsequent document actions. Generic
  Draft/catalog saves still do not enforce an expected-version check.
- PostgreSQL background jobs retain execution ownership beyond the Hangfire lease
  and signal cancellation when that ownership is lost.
- Operational balance checks include earlier open-month activity; profit-and-loss
  activity excludes synthetic fiscal-year closing entries.
- Reference-register fallback Unpost traverses recorder history, including future
  effective dates and multiple versions across pages, without cancelling a key twice.
- Periodic reference registers subordinate to a recorder distinguish automatic
  cancellation from intentional deletion. Moving a replacement value to an earlier
  date no longer lets an obsolete cancellation hide it; historical reads are preserved.
- Trade current-price reports and pricing lookup select prices by effective date
  from each source document's latest state. Cancelling one source preserves other
  posted prices; editing its date does not resurrect its superseded versions.

### Migration

- Run the updated Migrator before starting updated API/worker processes. The
  platform migration discovers existing periodic subordinate RR tables from metadata
  and adds internal `__is_recorder_cancellation` with default `false`. No application
  migration or handler change is needed for standard providers. Existing history is
  retained; previously incorrect states are not automatically reconstructed.
  See the [RR storage upgrade procedure](docs/architecture/external-app-upgrades.md#reference-register-storage-update).

- Follow the [3.3.0 → 3.4.0 upgrade guide](docs/architecture/external-app-upgrades.md#migrate-3-3-0-to-3-4-0)
  for target CLI acquisition, preview/apply and preservation of custom instructions.
- Use the [AI Development Kit guide](docs/guides/ai-development-kit.md) for
  development and ownership, and the [application verification guide](docs/guides/ai-development-kit-verification.md)
  for validation, test profiles and recovery.

## [3.3.0] - 2026-10-24

### Added

- Added `NGB.Platform.Mcp` and `NGB.Platform.Mcp.AspNetCore` for read-only MCP access
  to existing authorized business reads, reports, document flow and Effects, audit,
  Work Center, Notes and attachment metadata.
- Added stateless Streamable HTTP transport, OAuth resource discovery, bounded requests
  and responses, and public contracts for trusted application-specific read tools.
- Added the registered `FeatureManagement:Mcp` deployment flag and MCP composition
  in Property Management, Trade, Agency Billing, CRM and the external application template.
- Added `NGB.Platform.AiAssistant` and `NGB.Platform.AiAssistant.AspNetCore` for
  bounded, streaming conversations using the official MCP client and the current
  user's authorized read tools.
- Added replaceable `IChatClient` adapters in `NGB.Platform.AiAssistant.Ollama`,
  `NGB.Platform.AiAssistant.OpenAI`, `NGB.Platform.AiAssistant.Anthropic` and
  `NGB.Platform.AiAssistant.Bedrock` for native Ollama, OpenAI-compatible Chat
  Completions, Anthropic and Amazon Bedrock.
- Added the shared AI Assistant panel in `@ngbplatform/ui`, including page/record
  context, streamed Markdown answers, source links, an animated activity indicator,
  resizable desktop width, the top-bar toggle, cancellation, retry and new chat.
- Added the `FeatureManagement:AiAssistant` deployment flag in all four verticals
  and the external application template. AI Assistant is disabled by default and
  requires MCP. Provider credentials stay on the server; conversation state stays
  in browser memory. See the [AI Assistant guide](docs/guides/ai-assistant.md).
- Added separate unit/contract and HTTP/SDK integration test projects, external
  package-consumer checks and four-vertical MCP release gates.
- Registered the 3.2.0 → 3.3.0 external application upgrade path with a frozen
  published 3.2.0 source fixture. See the [MCP guide](docs/guides/mcp-server.md)
  for opt-in, current-user authentication and deployment settings.

### Changed

- MCP uses the existing API JWT bearer handler and NGB permissions for the current
  user. Its canonical endpoint derives from `Ngb:Hosting:PublicApiUrl` and the mapped
  route, with an optional `Mcp:Resource` override.
- Aligned platform, UI, template, documentation, release-tooling and performance
  workspace versions with 3.3.0. CLI examples use the application tool's version.
- Updated current creation and upgrade instructions for 3.3.0 while retaining
  historical release fixtures, compatibility baselines and the 3.1.0 → 3.2.0 path.

### Migration

- Follow the [3.2.0 → 3.3.0 upgrade guide](docs/architecture/external-app-upgrades.md#migrate-320-to-330)
  and deploy matching platform NuGet packages and `@ngbplatform/ui` together.
- MCP and AI Assistant are opt-in capabilities. Their adapters reuse existing
  application services, report calculations and authorization; they do not add
  write tools or arbitrary SQL access.

## [3.2.0] - 2026-10-11

### Added
- Added the independent `NGB.Platform.Templates` application starter with API, Migrator,
  Background Jobs, Vue, Keycloak and PostgreSQL, including working platform administration.
- Added application tooling for creation from local packages, upgrade preview/application
  and migration-aware deployment.
- Added the public frontend Tailwind preset and external-consumer checks for npm entry
  points, template startup and upgrades from a frozen published application fixture.
- See the [External applications and upgrades guide](docs/architecture/external-app-upgrades.md)
  for supported version transitions and certification requirements.

### Changed
- Unified NuGet/npm publication around certified artifacts and required release approval,
  with automatic selection of the matching certification run and registry verification.
- Start container builds, including CRM, after verified publication and use the released
  source commit for image tags and the deployment PR.

### Deprecated
- N/A

### Removed
- N/A

### Fixed
- Avoided slow indirect Cash Flow balance aggregation when account classification statistics are stale, without increasing database command timeouts.
- Made concurrent month-closing tests establish their required January activity before racing January and February operations.

### Security
- N/A

## [3.1.0] - 2026-10-06

### Added

- Added independent, authorized attachments and plain-text notes for Catalog Items, Documents and General Journal Entries.
- Added separate deployment-wide Attachments and Notes flags backed by `Microsoft.FeatureManagement`, disabled by default and applied at API startup.
- Added private MinIO direct upload/download, verified completion and logical deletion with indefinite object retention.
- Added attachment and note history to the parent AuditLog, including note text changes and downloads of retained completed files after logical deletion. No restoration action is provided.
- Added shared editor drawers under More → Attachments & Notes, counts, pagination and note concurrency.
- Added database-only expiration of abandoned pending uploads.
- Added PostgreSQL metadata migrations, local MinIO services based on a digest-pinned prebuilt image, and `Testcontainers.Minio` integration coverage.
- See the [Attachments & Notes guide](docs/architecture/attachments-and-notes.md) and [Feature Flags guide](docs/architecture/feature-flags.md) for upgrade and operating requirements.

## [3.0.0] - 2026-09-29

### Breaking changes
- Split provider-neutral ASP.NET Core hosting from `NGB.Platform.Api` into
  `NGB.Platform.Hosting.AspNetCore`; hosts that use shared authentication, health responses,
  branding, CORS, or canonical HTTP error handling must reference the new package.
- Moved fail-fast runtime definition validation into the explicit
  `NGB.Platform.Runtime.Hosting` adapter. Hosts must opt in with
  `AddNgbRuntimeStartupValidation()` after registering `AddNgbRuntime()`.
- Moved PostgreSQL HTTP exception mapping and health checks into
  `NGB.Platform.PostgreSql.AspNetCore`. PostgreSQL-backed web hosts must explicitly register
  `AddNgbPostgresExceptionMapping()` and `AddNgbPostgresHealthCheck(...)`.
- Split PostgreSQL Hangfire storage and recurring-job inspection from the provider-neutral
  background-jobs package into `NGB.Platform.BackgroundJobs.PostgreSql`; database provisioning is
  exposed by `NGB.Platform.PostgreSql`.
- Changed background-host bootstrap signatures to require a storage factory and database
  provisioner; low-level Hangfire registration now receives an explicit `JobStorage`.
- Added required batch/page members to public service and persistence interfaces, and replaced
  `IPlatformUserRepository.GetAllAsync` with paged reads.
- Extended positional paging/report DTOs, changing their constructor and deconstruction signatures;
  account-card totals and closing balance are now nullable.
- Changed `ReportControllerBase` to depend on `IReportDownloadService`. Interactive report HTTP
  requests reject nonzero offsets and `disablePaging=true`; clients must follow continuation cursors
  and use the export endpoint for complete downloads.
- Bounded catalog/document paging and record payload sizes; oversized writes must be split into
  smaller operations. See the migration guide for limits.
- Requires coordinated deployment of all `NGB.Platform.*` packages and `@ngbplatform/ui` at
  `3.0.0`; mixed 2.x/3.x platform graphs are unsupported.

### Added
- Dedicated hosting and provider-adapter packages with architecture tests that enforce dependency
  direction and prevent SQL, concrete storage providers, and ASP.NET Core concerns from leaking
  into provider-neutral layers.
- Complete backend and frontend coverage gates with per-file completeness validation.
- Direct report paging, inline group expansion, streamed XLSX downloads, and per-instance report
  request admission limits.
- Expanded Property Management performance scenarios, posting/reporting/read-regression probes,
  reproducible run manifests, and offline diagnostic and comparison tooling.

### Changed
- Batched high-volume read and write paths across catalogs, documents, reporting, registers,
  background processing, and vertical services to remove N+1 queries and reduce allocations.
- Aligned .NET package, assembly, telemetry, npm package, web-application, lockfile, and publishing
  versions on the 3.0 release line.
- Restructured `ngb-performance-tests-framework` and its runners, diagnostics, and analysis tools;
  aligned the private performance workspace and vertical suites with version 3.0.0.
- Improved frontend report browsing, request handling, and shared UI behavior across all four
  vertical applications.

### Fixed
- Hardened integration-test isolation, shared PostgreSQL fixture startup, schema migration
  concurrency, and deterministic paging behavior.
- Removed framework-specific package dependencies from reusable provider-neutral projects and
  moved them to their owning adapters.
- Fixed backend and frontend regressions across document lifecycle operations, reporting,
  authentication, Work Center, and vertical workflows, with expanded regression tests.
- Corrected performance-test posting semantics, dropped-iteration checks, breakpoint VU allocation,
  and HTTP metric grouping. See the [performance changelog](performance-tests/CHANGELOG.md).

### Migration
- Follow [Migrating from 2.0.0 to 3.0.0](docs/guides/migrating-to-3.0.md) before updating platform
  packages.

## [2.0.0] - 2026-08-15

### Breaking changes
- Replaced document action flags in `DocumentEffectsDto.Ui` with the canonical `DocumentEditorStateDto.Actions` contract.
- Removed `IDocumentUiEffectsContributor`; verticals now register action definitions, context enrichers, authorization evaluators, and availability evaluators.
- Removed `IDocumentService.GetDerivationActionsAsync`, `DocumentDerivationActionDto`, and the separate generic derivation HTTP routes.
- Changed `/api/documents/{documentType}/{id}/actions/{actionCode}` to require `Idempotency-Key` and `ExpectedVersion`, and to return `ExecuteDocumentActionResultDto`.
- Changed the public `DocumentControllerBase` constructor to receive the action query and dispatcher services.
- Added required transaction-management overloads to `IDocumentPostingService`; custom implementations must be updated.
- Document action execution requires stable concurrency versions; custom `IDocumentRepository` implementations must implement `IncrementVersionAsync`.
- Replaced the shared UI framework's `resolveDocumentActions`, derivation helpers, and UI-effects types with server-driven Document Actions and semantic target resolution.
- Requires coordinated API, background host, migrator, and web-client deployment; mixed `1.3.x`/`2.0.x` action clients are unsupported.

### Added
- Metadata-driven Document Actions registry, editor-state contract, unified dispatcher, optimistic concurrency, and idempotent command execution.
- Transactional platform outbox with retry, dead-letter history, health reporting, and Work Center projections.
- Permission-filtered Work Center tasks and notifications with cursor paging, claiming, snoozing, preferences, and SignalR invalidation.
- Property Management receivable reconciliation actions/tasks and CRM lead qualification/conversion derivations/tasks.
- Role-scoped CRM Work Center preferences for `Qualify lead`, `Convert qualified lead`,
  `Complete CRM activity`, `Lead qualified`, and `Opportunity won`.
- The `Complete CRM activity` task and the `Lead qualified` and `Opportunity won`
  informational notification flows.
- Shared Vue Work Center drawer, full-page view, notification preferences, and generic document-action execution.

### Changed
- Legacy document lifecycle endpoints now delegate to the unified action dispatcher.
- Agency Billing derivations and standard lifecycle actions are exposed through the common action registry.
- Replaced the generic `Task assigned` preference with concrete per-task and per-notification
  checkboxes. Definitions are enabled by default and shown only to users with an applicable role.
- Task and notification preferences are now independent. Disabling a task checkbox prevents that
  task from being created for the user; a task never creates a duplicate assignment notification.
- Platform and UI package versions are aligned at `2.0.0`.
- NuGet package validation compares future `2.x` public APIs with the `2.0.0` compatibility baseline.
- The public `@ngbplatform/ui` export snapshot is verified by package CI and `npm run test:all`.

### Removed
- Document action booleans from effects responses and the `DocumentUiEffects` contract.
- Separate derivation-action loading and the generic derive HTTP route; derivations now execute only through registered Document Actions.
- App-level `resolveDocumentActions` configuration from the shared UI framework.

### Security
- Document actions repeat authorization under the document row lock using a refreshed permission snapshot.
- Work Center source permissions are applied in SQL before counts and pagination.

### Migration
- Follow [Migrating from 1.3.1 to 2.0.0](docs/guides/migrating-to-2.0.md) before updating platform packages.

## [1.3.1] - 2026-07-11

### Added
- Added the CRM vertical with lead intake, qualification, conversion, opportunities, accounts,
  contacts, activities, reporting, demo data, background processing, and complete API and web hosts.
- Added CRM database migrations, migrator, watchdog, Docker Compose stack, integration tests, and
  shared UI consumption.
- Added official NuGet and npm package build, verification, trusted-publishing, and container-image
  workflows for coordinated platform releases.

### Changed
- Aligned platform NuGet packages and `@ngbplatform/ui` consumers on the `1.3.1` release line.
- Added production configuration and deployment fixes required by the CRM vertical.

### Fixed
- Ensured packaged dashboard stylesheets are included in consuming application publish output.
- Corrected CRM deployment configuration and the shared UI framework Vitest root.

## [1.2.0] - 2026-06-20

### Added
- Added platform users, roles, permissions, role assignments, effective-access inspection, and
  access-audit capabilities.
- Added permission definitions and role defaults for platform metadata, reports, accounting, and
  Property Management features.
- Added Keycloak administration integration and resilient user-provisioning operations.
- Added permission-aware document, catalog, report, audit-log, administration, main-menu, and
  command-palette services.
- Added security management UI for users, roles, permission matrices, effective access, and access
  audit, including backend integration, frontend browser, and end-to-end coverage.

### Changed
- Applied permission filtering to application navigation, metadata lists, reports, editor actions,
  audit data, and permission-aware landing pages.
- Added scoped security caching and memoization to reduce repeated permission and metadata work.

### Security
- Enforced server-side authorization for protected platform and vertical resources using the
  current user's effective permission snapshot.

## [1.1.1] - 2026-05-19

### Added
- Grafana k6 + TypeScript performance testing workspace under `performance-tests`.
- Reusable vertical-neutral NGB performance framework with Keycloak auth, typed env parsing, HTTP client wrapper, custom metrics, profiles, thresholds, summary export, and generic NGB API clients.
- Property Management smoke, baseline, business-day, reporting regression, load, stress, spike, and soak performance scenarios.
- Property Management platform-read, platform-read-capacity, platform-mixed-capacity, platform-breakpoint, platform-reporting, document-lifecycle, audit, maintenance, concurrency, and destructive write-heavy performance scenarios.
- Initial Trade and Agency Billing performance smoke scaffolds.
- Performance testing documentation, runner scripts, and CI type-check workflow.
- Reusable multi-scenario workload composition for vertical packages while keeping the shared performance framework vertical-neutral.
- Write-heavy profile overrides in the PM performance `.env.example` and documented `.env.write.local` workflow.

## [1.0.0] - 2026-04-23

### Added
- Initial public release of **NGB Platform 1.0**.
- Core platform modules for building metadata-driven business applications.
- Platform hosts for API delivery, background jobs, health monitoring, and schema deployment.
- Platform engines for accounting, operational registers, reference registers, and append-only business audit logging.
- PostgreSQL-based persistence and migration support.
- Demo industry solutions, including Property Management and Trade.
- Shared UI workspace and web application foundations.

### Notes
- This release establishes the first public baseline of the NGB Platform repository.

[Unreleased]: https://github.com/ngbplatform/ngb/compare/v3.7.0...HEAD
[3.7.0]: https://github.com/ngbplatform/ngb/compare/v3.6.0...v3.7.0
[3.6.0]: https://github.com/ngbplatform/ngb/compare/v3.5.0...v3.6.0
[3.5.0]: https://github.com/ngbplatform/ngb/compare/v3.4.0...v3.5.0
[3.4.0]: https://github.com/ngbplatform/ngb/compare/v3.3.0...v3.4.0
[3.3.0]: https://github.com/ngbplatform/ngb/compare/v3.2.0...v3.3.0
[3.2.0]: https://github.com/ngbplatform/ngb/compare/v3.1.0...v3.2.0
[3.1.0]: https://github.com/ngbplatform/ngb/compare/v3.0.0...v3.1.0
[3.0.0]: https://github.com/ngbplatform/ngb/compare/v2.0.0...v3.0.0
[2.0.0]: https://github.com/ngbplatform/ngb/compare/v1.3.1...v2.0.0
[1.3.1]: https://github.com/ngbplatform/ngb/compare/v1.2.0...v1.3.1
[1.2.0]: https://github.com/ngbplatform/ngb/compare/v1.1.1...v1.2.0
[1.1.1]: https://github.com/ngbplatform/ngb/compare/v1.0.0...v1.1.1
[1.0.0]: https://github.com/ngbplatform/ngb/releases/tag/v1.0.0
