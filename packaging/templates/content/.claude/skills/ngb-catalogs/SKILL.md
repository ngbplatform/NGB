---
name: ngb-catalogs
description: Add or change NGB catalog metadata, typed storage, upsert validation and catalog API/UI behavior in an external application.
---

Use for catalog implementation, not document posting or arbitrary database tables.
Start with the installed SDK version, existing definitions and provider registrations.

1. Read [catalog contracts](../../../ai/vendor/references/catalogs.md). Identify the type code,
   fields, parts, supported hierarchy and required public storage interface.
2. Add the definition, provider adapter and immutable migration in their respective
   projects. Register the contributor explicitly. For every catalog that declares
   tables, [register `ICatalogTypeStorage`](../../../ai/vendor/references/catalogs.md#required-storage-registration)
   for its catalog code in DI, even for HTTP-only CRUD. Check the provider
   registration alongside the metadata before submitting changes.
   Use [named DraftString arguments](../../../ai/vendor/references/persistence.md#draftstring-parameters).
   For each column, set a distinct SQL `parameterName` matching `^[a-z_][a-z0-9_]*$`.
   Put draft text in `prefix`. Check these bindings even when only a build is available.
   Map `ColumnType.String` to PostgreSQL `text`, including bounded fields; use a
   `CHECK` for the database length limit. `varchar(n)` fails SDK schema validation.
   Validate the migrated schema before CRUD tests. In the Equipment Inspection
   fixture, call `await host.ValidateCatalogSchemaAsync()` after host startup.
   For other hosts, follow [schema validation](../../../ai/vendor/references/persistence.md#typed-schema-validation-and-posted-document-guards).
3. Specify invalid payloads and authorization outcomes before implementing the
   validator. Use the public application service and shared UI contracts.
   Use [list search and lookup](../../../ai/vendor/references/catalogs.md#list-search-and-lookup)
   with `?search=` on the paged list and `/lookup?q=` for suggestions.
   The list treats `q` as a field filter and rejects unknown fields with HTTP 400.
   For [rejected writes](../../../ai/vendor/references/testing.md#rejected-writes-and-filtered-counts),
   verify saved IDs and values. A search matching only the rejected value
   must remain empty. Count only committed records in concurrent cases.
4. Run `node infrastructure/ngb.mjs validate --profile build`,
   `node infrastructure/ngb.mjs test` and
   `node infrastructure/ngb.mjs test --profile integration`.
5. For UI changes, run `node infrastructure/ngb.mjs test --profile e2e` and check
   the [record display name and standard actions in the drawer](../../../ai/vendor/references/frontend.md#catalog-drawer-headers-and-actions).
   Check that an unauthorized user is rejected by the backend as well as the UI.

Done: definition/storage/migration agree, real CRUD/filter paths and negative
cases pass, and startup/repeated migration preserve existing records.

For Where used, declare the lookup on the actual referencing field. Verify the owning catalog or document and the location name on a saved target. See [direct reference discovery](../../../ai/vendor/references/documents.md).
