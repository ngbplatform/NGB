---
title: "Background Jobs Deep Dive"
description: "How NGB uses dedicated Background Jobs hosts and runtime composition for scheduled platform work."
---

# Background Jobs Deep Dive

A dedicated Jobs host runs scheduled work and background workers. It shares
Runtime and persistence services with the API. The application chooses the
jobs, policies and modules to register. See the [catalog](/reference/background-job-catalog)
for built-in IDs and schedule resolution.

## Chapter navigation

- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
- [Watchdog Deep Dive](/platform/watchdog-deep-dive)
- [Migrator Deep Dive](/platform/migrator-deep-dive)
- [Documentation Map](/reference/documentation-map)

## Host registration

`NGB.BackgroundJobs/Hosting/BackgroundJobsHostingExtensions.cs` provides
`AddNgbBackgroundJobs(...)`. The host initializes infrastructure, registers
Runtime and the database provider, then maps the middleware and endpoints.

For a working example, `NGB.PropertyManagement.BackgroundJobs/Program.cs`
adds its own modules and jobs. Another application can use the same hosting
extensions with different registrations.

## What this means architecturally

The scheduler invokes registered jobs through the worker host. A job can use
the same application services and transaction boundaries as an API request.

That is the correct model for:

- deterministic scheduled work;
- controlled DI/composition;
- host-specific observability;
- job dashboards and operational endpoints.

## Recommended responsibilities

Background jobs host should own:

- scheduled execution;
- job dashboard exposure;
- operational health for job infrastructure;
- bounded, idempotent platform jobs;
- vertical registration of job catalog extensions.

## What should not live there

- user-facing HTTP CRUD controllers;
- direct UI concerns;
- vertical business logic that is only meaningful in synchronous request flow and has no background execution need.

## Related pages

- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
- [Watchdog Deep Dive](/platform/watchdog-deep-dive)
- [Migrator Deep Dive](/platform/migrator-deep-dive)
