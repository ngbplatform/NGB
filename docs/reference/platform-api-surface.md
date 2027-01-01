---
title: Platform API surface
description: Verified API-host shape for NGB, including authentication, health checks, external links, and the document-oriented application boundary.
---

# Platform API surface

<div class="doc-badge-row">
  <span class="doc-badge doc-badge--verified">Verified</span>
  <span class="doc-badge doc-badge--inferred">Scope interpretation</span>
</div>

The shared API exposes application services over HTTP. The host registers
authentication and health checks, connects Runtime to a persistence provider,
maps controllers and adds application-specific integrations. For setup, see
[host composition](/start-here/host-composition).

## Authentication surface

`NGB.Hosting.AspNetCore` provides these Keycloak integrations.

- JWT bearer authentication;
- issuer validation against `KeycloakSettings:Issuer`;
- audience validation against configured `KeycloakSettings:ClientIds`;
- role extraction from Keycloak claim shapes such as `realm_access`, `resource_access`, `role`, and `roles`;
- an admin-console cookie/OIDC mode for interactive admin scenarios.

Configure the issuer, accepted client IDs and role mappings for your deployment.

## Document-oriented application boundary

`IDocumentService` and the action services support the following operations.

- metadata discovery;
- paging and point reads;
- cross-type lookup;
- draft create, update, and delete;
- action execution and trusted draft derivation;
- relationship graph access;
- document effects access.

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

## Example host integrations

The Property Management sample in `NGB.PropertyManagement.Api/Program.cs`
combines these integrations. Choose the subset your application requires.

- PostgreSQL health checks;
- Keycloak health checks;
- structured logging through Serilog;
- [OpenTelemetry export](../architecture/observability.md) for metrics, traces and projected log events;
- external links for Watchdog and Background Jobs;
- `IMainMenuContributor` and command-palette search integration;
- `IReportVariantAccessContext` replacement for HTTP-aware reporting access.

## Related pages

- [API](/platform/api)
- [API source map](/platform/api-source-map)
- [API runtime PostgreSQL integration](/platform/api-runtime-postgres-integration)
- [Configuration reference](/reference/configuration-reference)
