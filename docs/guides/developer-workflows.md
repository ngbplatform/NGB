---
title: Developer Workflows
---

# Developer Workflows

Extend NGB by defining the business behavior in the application module,
registering it in the hosts that use it and verifying the result through
the shared APIs. The workflows below cover documents, accounting, registers
and reports.

## Shared implementation points

| Area | Where to look |
| --- | --- |
| Document operations | `NGB.Runtime/Documents/DocumentService.cs` |
| Report execution and planning | `NGB.Runtime/Reporting/ReportEngine.cs` and `ReportExecutionPlanner.cs` |
| PostgreSQL datasets | `NGB.PostgreSql/Reporting/PostgresReportDatasetCatalog.cs` and `IPostgresReportDatasetSource.cs` |
| SQL generation and execution | `NGB.PostgreSql/Reporting/PostgresReportSqlBuilder.cs` and `PostgresReportDatasetExecutor.cs` |
| Schema deployment | `NGB.Migrator.Core/PlatformMigratorCli.cs` |

For an application example, compare the Property Management API registrations
in `NGB.PropertyManagement.Api/Program.cs` with the startup sequence in
`docker/pm/migrator/seed-and-migrate.sh`. Use your own module names, paths
and seed commands.

## Recommended order of work

When adding a new business capability, the safest order is:

1. decide the business invariant and lifecycle;
2. define metadata and user-facing shape;
3. add database schema and migration;
4. wire runtime behavior;
5. wire provider-specific persistence or dataset bindings;
6. compose the vertical host;
7. add tests before polishing UI behavior.

## Guides in this section

- [Platform Extension Points](/guides/platform-extension-points)
- [Add a Document with Accounting and Registers](/guides/add-document-with-accounting-and-registers)
- [Add a Canonical Report](/guides/add-canonical-report-workflow)
- [Add a Composable Report](/guides/add-composable-report-workflow)

## Practical rule

In NGB, business features are not added by pushing logic into the API host.

The API host composes modules. The runtime orchestrates use cases. The PostgreSQL provider persists or executes provider-specific query paths. Definitions and metadata describe what the system is supposed to do. This separation is visible in the verified anchors and should remain true for every new feature.
