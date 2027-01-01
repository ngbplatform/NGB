---
title: "API"
description: "How NGB.Api and vertical API hosts expose the platform through ASP.NET Core."
---

# API

<div class="doc-status-row">
  <span class="doc-badge doc-badge-verified">Verified host composition</span>
  <span class="doc-badge doc-badge-inferred">Surface interpretation</span>
</div>

> File-level companion page: [API source map](/platform/api-source-map)

The `NGB.Api` package provides the shared HTTP surface. Each application
creates an executable ASP.NET Core host, registers its own modules and
selects the optional capabilities to expose.

### Shared API module
`NGB.Api.csproj` shows the shared API layer depends on:

- ASP.NET Core
- contracts/application abstractions/runtime
- JWT authentication, OpenAPI, Swagger, and HTTP resilience packages
- `NGB.Hosting.AspNetCore` for reusable web-host integration

### Application host composition

Compose the services required by your deployment. The Property Management
example in `NGB.PropertyManagement.Api/Program.cs` includes the following.

- shared infrastructure and logging
- health checks
- runtime registration and explicit `AddNgbRuntimeStartupValidation()`
- PostgreSQL provider registration
- vertical module registration
- controller mapping
- optional `AddNgbMcp` / `MapNgbMcp` composition, controlled by `FeatureManagement:Mcp`
- auth/cors/exception pipeline

Authentication, branding, CORS, health responses, and global error handling are owned by
`NGB.Hosting.AspNetCore`. PostgreSQL exception mapping and health checks are owned by
`NGB.PostgreSql.AspNetCore` and must be registered explicitly by the host.

Applications can register [Communications](/guides/communications#configure-and-deploy)
to expose message preparation, history and delivery preferences. Jobs handles
the actual dispatch.

## Why this matters for docs and extension work

When documenting or extending API behavior, keep three concerns separate:

1. **Shared API capabilities**
2. **Vertical host composition**
3. **Runtime business orchestration**

Do not describe host startup code as if it were runtime logic, and do not describe runtime orchestration as if it were an ASP.NET concern.

## Continue with

- [MCP Server setup and tool reference](/guides/mcp-server)
- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
- [Runtime](/platform/runtime)
- [Host composition](/start-here/host-composition)
