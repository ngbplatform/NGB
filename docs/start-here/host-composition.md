---
title: Host composition
description: How an NGB vertical host composes NGB.Api, NGB.Runtime, NGB.PostgreSql, vertical modules, and operational hosts.
---

# Host composition

<div class="doc-badge-row">
  <span class="doc-badge doc-badge--verified">Verified</span>
  <span class="doc-badge doc-badge--inferred">Inferred</span>
</div>

An NGB application chooses the modules to register in each executable host.
The API handles requests, Jobs executes background work, Watchdog monitors
endpoints and Migrator applies schema changes. Platform libraries provide
the shared services. The application supplies its definitions, policies
and provider registrations.

## What host composition means in NGB

Start with the generated application's `Program.cs` files. Keep business
rules in application services. Register those services in every host that
executes them. For example, an API that prepares a message and a Jobs host
that dispatches it need [matching providers](/guides/communications#add-a-channel).

## The API host pattern

For an ASP.NET Core application using PostgreSQL, compose the API in this order.

1. Create the host and configure logging, health checks and the connection string.
2. Register `AddNgbRuntime()`, `AddNgbRuntimeStartupValidation()` and `AddNgbRuntimeAuthorization()`.
3. Register `AddNgbPostgres(connectionString)` and the application's modules.
4. Configure authentication, controllers, error handling and optional services.
5. Build the app and map the endpoints.

To export telemetry, API, Background Jobs and Watchdog can each call
`builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment)`
before adding their host modules. `NGB.Platform.OpenTelemetry` owns the optional
SDK pipeline. Business modules can emit measurements through `NGB.Tools`
without referencing that package. See [host registration and sampling](../architecture/observability.md#ownership-and-data-flow).

Web concerns are split between `NGB.Hosting.AspNetCore` (authentication, CORS, error handling,
branding, health responses) and `NGB.PostgreSql.AspNetCore` (PostgreSQL exception mapping and
health probes). Register `AddNgbPostgresExceptionMapping()` and
`AddHealthChecks().AddNgbPostgresHealthCheck(connectionString)` explicitly.

## The background jobs host pattern

A PostgreSQL Jobs host calls `AddNgbBackgroundJobs(PostgresHangfireJobStorageFactory.Create)`
and `EnsureInfrastructureAsync(new PostgresDatabaseProvisioner())`. Register
Runtime with startup validation, PostgreSQL, `AddNgbPostgresBackgroundJobsAdapter()`
and the application modules needed by the jobs. Register PostgreSQL HTTP
exception mapping and health checks explicitly.

## The watchdog host pattern

Register NGB Watchdog hosting, build the app, enable the middleware and map
the endpoints. Configure the health URLs for the services in your deployment.
Watchdog does not need the application's document or reporting modules.

## The migrator host pattern

Make application migration assemblies discoverable before delegating to
[`PlatformMigratorCli`](/reference/migrator-cli). Application-specific seed
commands belong to the executable host.

## Example host registrations

The Property Management sample shows how one application applies these
patterns. The generated starter has its own host names and registrations.

| Example file | What to inspect |
| --- | --- |
| `NGB.PropertyManagement.Api/Program.cs` | Shared API services, module registration and record communication scenarios |
| `NGB.PropertyManagement.BackgroundJobs/Program.cs` | Job runner, module services and delivery workers |
| `NGB.PropertyManagement.Watchdog/Program.cs` | Health UI and endpoints |
| `NGB.PropertyManagement.Migrator/Program.cs` | Migration assembly discovery and optional `seed-defaults` and `seed-demo` commands |

## Related pages

- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
- [Ops Hosts and Bootstraps Source Map](/platform/ops-hosts-and-bootstraps-source-map)
- [Ops and Tooling Subsystem Dense Source Map](/platform/ops-tooling-dense-source-map)
- [Manual local runbook](/start-here/manual-local-runbook)
