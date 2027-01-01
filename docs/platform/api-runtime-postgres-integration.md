---
title: API runtime PostgreSQL integration
description: How the API host composes NGB.Api, NGB.Runtime, NGB.PostgreSql, and the vertical modules.
---

# API runtime PostgreSQL integration

## Compose an API host

The application host connects the platform's HTTP endpoints to Runtime and
the database provider. For a PostgreSQL deployment, register these services
in the host.

1. Configure the ASP.NET Core host, authentication and application connection string.
2. Register `AddNgbRuntime()`, `AddNgbRuntimeStartupValidation()` and `AddNgbRuntimeAuthorization()`.
3. Register `AddNgbPostgres(connectionString)` and the application's modules.
4. Configure controllers, exception mapping, health probes and external links.
5. Build the host and map the endpoints.

## Why the split matters

### NGB.Api

Provides the reusable host/web surface for ASP.NET Core concerns.

### NGB.Runtime

Owns orchestration, document workflow, reporting flow, explainability surfaces, and business execution.

### NGB.PostgreSql

Provides the concrete provider implementation that satisfies runtime persistence/reporting contracts.

## Integration rule

Keep application-specific registration in the host. For a worked example,
see `NGB.PropertyManagement.Api/Program.cs`. Replace its module registrations
with your own when composing another application.

## Related pages

- [HTTP → Runtime → PostgreSQL Execution Map](/architecture/http-runtime-postgres-execution-map)
- [Runtime Execution Core Dense Source Map](/platform/runtime-execution-core-dense-source-map)
- [PostgreSQL Source Map](/platform/postgresql-source-map)
