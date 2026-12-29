# Ownership and upgrade rules

`ai/vendor/` and rendered `ngb-*` skills are official content. `ai/custom/`, custom
skill sources, project code, tests and `ngb.config.json` belong to the application.
Root `AGENTS.md`/`CLAUDE.md` contain bounded NGB blocks; text outside them survives
byte-for-byte. Custom `app-*` adapters are generated from their canonical sources.

`ai sync` without `--to` uses the installed Kit. It does not discover a new release.
A different SDK version needs `upgrade --to <exact-version>`, which coordinates
SDK, UI, CLI and Kit changes. A new template installation does not rewrite an
existing application. Preview never writes application files or local caches.

For an application on 3.6.0, preview the 3.7.0 transition with
`node infrastructure/ngb.mjs upgrade --app . --to 3.7.0`. Review any conflicts
and apply the approved plan with the same CLI and `--apply`.

When bringing a generated application to the revised browser gate, merge the
updated template's `web/tests/e2e/acceptance.ts` into its application-owned
helper. Update its schema 2 case bindings and server evidence together. The
[document outcomes](browser-acceptance.md#document-outcomes-in-schema-version-2)
describe the probes used by the CLI.

Three-way comparison uses verified old bytes, local bytes and incoming bytes.
Unchanged files update; local-only changes remain customized. Changed upstream
content conflicting with local edits requires a decision. Local deletion is a
change. New official paths never implicitly adopt existing unowned files.

Resolution data has `schemaVersion: 1`, the preview's `planSha256`, and a `decisions`
array. Each decision contains its conflict `id` and `choice`: `local`, `incoming`
or `replacement`. A replacement also contains reviewed UTF-8/LF `content`.
Decisions are not executable hooks. Any input change invalidates the plan digest.
Keeping a customization does not prove that its required contracts still hold.

Applied changes retain a private recovery receipt under `.ngb/transactions/`.
An incomplete transaction blocks further writes until recovery is reviewed with
`node infrastructure/ngb.mjs recover`. Read [interrupted transactions](recovery.md)
before applying recovery; never delete its journal or lock to suppress a
diagnostic. Database migration and deployment remain separate, with the
established backup requirement.

## Accounting guard migration in 3.4.0

The platform migration `V2026_11_08_0100__accounting_posting_boundary.sql` replaces
ledger guards to reject writes before a later closed month. It preserves ledger
rows, turnovers, snapshots and closed-period markers. Run the target Migrator
before starting matching hosts, as for the RR migration below. A successful
migration does not certify that historical snapshots were already correct.
Previously affected periods require explicit review and authorized reopening/
closing, respecting fiscal-year dependencies. Keep Evolve ordering and checksum
validation enabled; an out-of-order error requires inspecting the migration
sequence, not globally enabling OutOfOrder.

## Reference-register migration in 3.4.0

Updating packages does not execute SQL. Update the application's Migrator together
with its API/workers, preserve a verified consistent backup, stop the old processes,
run the target Migrator, and start matching target hosts only after it succeeds.
The API and worker do not perform this migration at startup. Use a maintenance
window because the DDL acquires table locks; do not mix reader/writer versions.

The platform migration discovers periodic `SubordinateToRecorder` RR tables from
application metadata and adds `__is_recorder_cancellation boolean NOT NULL DEFAULT
false`. No per-application migration or standard handler change is required. New
registers receive the column through the normal schema service. A business-field
or unowned-column collision stops migration without overwriting application data.

Existing history and ordinary deletion meanings are preserved. Do not guess and
bulk-relabel old tombstones or claim old incorrect states were automatically
repaired. Investigate an affected document before an authorized lifecycle correction,
including any closed-period restrictions. Custom SQL depending on the entire row
shape and custom effective-state readers need review. Standard DTOs and business
field dictionaries do not expose the internal flag.

## Communications migration in 3.7.0

Preserve the existing `WorkCenterGateway` and `NotificationChannel` contracts.
Exercise the optional `NotificationDeliveryChannel` methods separately. Stop the
old API and Jobs, run the 3.7.0 Migrator and start the matching hosts. Merge host
wiring and private configuration explicitly before enabling external delivery.
See [outbound communications](communications.md).
