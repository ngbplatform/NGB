---
title: Platform API surface
description: Verified API-host shape for NGB, including authentication, health checks, external links, and the document-oriented application boundary.
---

# Platform API surface

<div class="doc-badge-row">
  <span class="doc-badge doc-badge--verified">Verified</span>
  <span class="doc-badge doc-badge--inferred">Scope interpretation</span>
</div>

## Verified anchors

```text
NGB.Api/NGB.Api.csproj
NGB.PropertyManagement.Api/Program.cs
NGB.Application.Abstractions/Services/IDocumentService.cs
NGB.Hosting.AspNetCore/Identity/DependencyInjection.cs
NGB.PostgreSql.AspNetCore/DependencyInjection/PostgresAspNetCoreServiceCollectionExtensions.cs
```

## What is directly visible

The verified API host composition shows that the reusable API layer is assembled from:

- health checks;
- Keycloak-backed authentication;
- runtime + PostgreSQL wiring;
- controller-based API endpoints;
- external-link contributions for Watchdog and Background Jobs;
- reporting-access context integration.

## Authentication surface

The verified Keycloak DI layer confirms that the reusable API stack supports:

- JWT bearer authentication;
- issuer validation against `KeycloakSettings:Issuer`;
- audience validation against configured `KeycloakSettings:ClientIds`;
- role extraction from Keycloak claim shapes such as `realm_access`, `resource_access`, `role`, and `roles`;
- an admin-console cookie/OIDC mode for interactive admin scenarios.

This matters because API configuration is not just “turn auth on.” The reusable layer already expects a concrete issuer, client-id set, and role mapping strategy.

## Document-oriented application boundary

The verified `IDocumentService` contract shows that the platform API surface is broader than CRUD. At the application boundary it already supports:

- metadata discovery;
- paging and point reads;
- cross-type lookup;
- draft create, update, and delete;
- action execution and trusted draft derivation;
- relationship graph access;
- document effects access.

That is the strongest direct evidence that the reusable API layer is built around business operations, not only generic row mutation.

Interactive lifecycle and derivation actions go through `IDocumentActionQueryService` and
`IDocumentActionDispatcher`, including authorization, idempotency, and concurrency checks.
`IDocumentSystemLifecycleService` exposes post/unpost/repost and deletion-marking operations for
trusted seeders, migrators, and background workflows. See
[Document Actions and Work Center API](/reference/document-actions-work-center-api).

The [Communications API](/reference/communications) exposes record capabilities,
message preparation, preview, queueing, delivery history and authorized resend.
Work Center also exposes versioned [delivery preferences](/reference/communications#delivery-preferences).

## Print previews and incoming references

| Request | Application service | Required grants |
| --- | --- | --- |
| `GET /api/documents/{documentType}/{id}/print-preview` | `IDocumentPrintService.PrepareAsync` returns a bound sheet or the saved document for universal printing. | `view` and `print` on the document type |
| `GET /api/business-objects/where-used` | `IReferenceUsageService.GetAsync` pages direct referring records and returns counts across all matching pages. | `view` and `view_where_used` on the target type, plus `view` on each returned source type |

The [Output Templates and Reference Explorer guide](/guides/output-templates-and-where-used) covers the query parameters, response fields and equivalent MCP call.

## Host-level integrations visible in PM

The verified PM API program wires in:

- PostgreSQL health checks;
- Keycloak health checks;
- structured logging through Serilog;
- [OpenTelemetry export](../architecture/observability.md) for metrics, traces and projected log events;
- external links for Watchdog and Background Jobs;
- `IMainMenuContributor` and command-palette search integration;
- `IReportVariantAccessContext` replacement for HTTP-aware reporting access.

## What this page intentionally does not claim

This page describes the reusable API host shape and the verified application boundary. It is not a full endpoint-by-endpoint route catalog, because the current verified anchor set is stronger on host composition and service contracts than on controller inventory.

## Related pages

- [API](/platform/api)
- [API source map](/platform/api-source-map)
- [API runtime PostgreSQL integration](/platform/api-runtime-postgres-integration)
- [Configuration reference](/reference/configuration-reference)
