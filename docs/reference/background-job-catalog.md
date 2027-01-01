---
title: Background job catalog
description: Built-in NGB jobs, schedule resolution, maintenance and application job registration.
---

# Background job catalog

<div class="doc-badge-row">
  <span class="doc-badge doc-badge--verified">Verified</span>
  <span class="doc-badge doc-badge--inferred">Operational interpretation</span>
</div>

NGB provides a catalog of jobs and a schedule provider. The application
registers its own jobs alongside the platform jobs. A job ID identifies
the work. The schedule determines whether and when Hangfire runs it.

## Platform jobs

`PlatformJobCatalog` in `NGB.BackgroundJobs/Catalog` defines the following IDs.
The first seven belong to `NightlyPack`. Their actual run times depend on
the host configuration.

| Job ID | Purpose |
| --- | --- |
| `platform.schema.validate` | Validate the platform schema |
| `accounting.integrity.scan` | Scan for accounting inconsistencies |
| `audit.health` | Check audit health |
| `opreg.finalization.run_dirty_months` | Finalize operational register months marked dirty |
| `opreg.ensure_schema` | Ensure the operational register schema exists |
| `refreg.ensure_schema` | Ensure the reference register schema exists |
| `accounting.aggregates.drift_check` | Check accounting aggregates for drift |
| `accounting.operations.stuck_monitor` | Monitor stuck accounting operations |
| `accounting.general_journal_entry.auto_reverse.post_due` | Post due journal entry reversals |

## Host-level scheduler settings

`ConfigurationJobScheduleProvider` reads the `BackgroundJobs` section by
default. The following defaults apply before the host supplies overrides.

| Key under `BackgroundJobs` | Default | Effect |
| --- | --- | --- |
| `Enabled` | `true` | Turning this off removes the catalog's recurring schedules |
| `DefaultTimeZoneId` | `UTC` | Time zone for jobs without an override |
| `NightlyCron` | Unset | Fallback schedule for eligible jobs without their own cron |
| `NightlyExcludedJobIds` | Stuck monitor and due reversals | Excludes these IDs from the fallback schedule |
| `Jobs:<job-id>:Enabled` | `true` | Turning this off also prevents fallback for this job |
| `Jobs:<job-id>:Cron` | Unset | Explicit Hangfire cron expression for this job |
| `Jobs:<job-id>:TimeZoneId` | Unset | Overrides the default time zone |

The provider tries the job's cron first, then the nightly fallback if allowed.
With neither, the job has no recurring schedule. An application job can
inherit `NightlyCron` even if it has no entry under `Jobs`. Give it an
explicit schedule or exclude it when that would be inappropriate.

## Outbound communications

The Jobs host schedules `communications.maintenance` separately from the
catalog when Communications is enabled. It runs hourly in UTC by default.
It prunes eligible history and cleans up temporary or released files in
separate bounded batches. Setting `Communications:RetentionDays` to zero
stops history pruning while file cleanup continues. Delivery workers poll
independently. See [retention and cleanup](/reference/communications#retention-and-cleanup)
and [job notifications](/reference/communications#job-notifications).

## Register an application job

1. Assign a stable ID and register it in the application's job catalog.
2. Register the job implementation and the application services it calls in the Jobs host.
3. Configure the schedule and time zone. Check the effective recurring job in Hangfire.

### Property Management example

The sample registers `pm.rent_charge.generate_monthly` in
`PropertyManagementBackgroundJobCatalog`. `GenerateMonthlyRentChargesJob`
delegates the work to `GenerateMonthlyRentChargesService`. The development
configuration in `NGB.PropertyManagement.BackgroundJobs/appsettings.Development.json`
sets `NightlyCron` to `0 3 * * *` and overrides these schedules.

| Job ID | Example cron (UTC) |
| --- | --- |
| `accounting.operations.stuck_monitor` | `*/5 * * * *` |
| `accounting.general_journal_entry.auto_reverse.post_due` | `*/15 * * * *` |
| `pm.rent_charge.generate_monthly` | `0 5 * * *` |

## Related pages

- [Background Jobs](/platform/background-jobs)
- [Background Jobs Deep Dive](/platform/background-jobs-deep-dive)
- [Configuration reference](/reference/configuration-reference)
