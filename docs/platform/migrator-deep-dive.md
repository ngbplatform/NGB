---
title: "Migrator Deep Dive"
description: "How NGB uses dedicated migrator hosts, pack discovery, repair, dry-run, and seed flows."
---

# Migrator Deep Dive

NGB applications use `NGB.Migrator.Core` to discover migration packs,
plan changes and apply them in dependency order. The executable host loads
the application's packs and decides whether to expose seed commands.

## Chapter navigation

- [Migrator CLI](/reference/migrator-cli)
- [Host Composition and DI Map](/architecture/host-composition-and-di-map)
- [Background Jobs Deep Dive](/platform/background-jobs-deep-dive)
## Verified source anchors

### Application host example

`NGB.PropertyManagement.Migrator/Program.cs` loads its PostgreSQL module
assembly for pack discovery. It handles `seed-defaults` and `seed-demo`
locally and delegates other commands to `PlatformMigratorCli.RunAsync(args)`.
The two seed commands are specific to this host.

### Shared CLI supports operational-grade migration modes

Confirmed in:

- `NGB.Migrator.Core/PlatformMigratorCli.cs`

Verified behavior includes:

- `--k8s`
- `--repair`
- `--dry-run`
- `--list-modules`
- `--info`
- `--show-scripts`
- module filtering
- schema lock options
- environment-variable based connection string/app-name configuration
- deterministic pack discovery and printed migration plan

### Docker compose bootstrap uses migrate → seed-defaults → optional seed-demo

Confirmed in:

- `docker/pm/migrator/seed-and-migrate.sh`

## Why the migrator matters architecturally

NGB treats database schema deployment as a first-class operational concern.

That is the right stance for a platform with:

- embedded migration resources;
- multiple packs/modules;
- vertical-specific hosts;
- Kubernetes-oriented deployment expectations.

## Recommended operational sequence

1. discover migration packs;
2. plan/inspect;
3. apply with locking;
4. seed defaults required for platform behavior;
5. optionally seed demo data;
6. keep hosts dependent on successful migrator completion.

## Review checklist

- Does the vertical have a dedicated migrator host?
- Are packs discoverable deterministically?
- Are dry-run/info paths usable in CI/CD?
- Is schema lock behavior explicit?
- Are defaults/demo seed flows separated?

## Related pages

- [Background Jobs Deep Dive](/platform/background-jobs-deep-dive)
- [Watchdog Deep Dive](/platform/watchdog-deep-dive)
