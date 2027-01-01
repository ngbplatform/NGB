---
title: "Watchdog Deep Dive"
description: "How NGB uses a dedicated Watchdog host for health and operability visibility."
---

# Watchdog Deep Dive

Watchdog collects health results for the targets configured by the deployment.
Use the shared hosting extensions to expose the health UI and choose which
services your application monitors.

## Chapter navigation

- [Background Jobs Deep Dive](/platform/background-jobs-deep-dive)
- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
- [Runtime Request Flow](/architecture/runtime-request-flow)
## Host registration

`NGB.Watchdog/Hosting/WatchdogHostingExtensions.cs` provides `AddNgbWatchdog(...)`.
The application host builds the pipeline, maps the endpoints and configures
the [health targets](/reference/configuration-reference#watchdog-host).

For example, `NGB.PropertyManagement.Watchdog/Program.cs` starts the sample
host. `docker-compose.pm.yml` supplies its service dependencies and local
addresses. The sample monitors Watchdog, the API and Background Jobs.

## Architectural role

Watchdog is the platform’s consolidated health and operability host.

It should answer:

- is the deployment alive?
- are core services reachable?
- are operators able to inspect health from one place?

## Recommended design rules

- keep watchdog separate from the main API host;
- aggregate health of the deployment, not only the watchdog process itself;
- make links to operational tooling easy to discover;
- treat it as an ops-facing host, not a business API.

## Related pages

- [Background Jobs Deep Dive](/platform/background-jobs-deep-dive)
- [Migrator Deep Dive](/platform/migrator-deep-dive)
- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
