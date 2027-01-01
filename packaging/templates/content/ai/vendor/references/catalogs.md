# Catalog definitions, storage and validation

Target: NGB 3.7.0. Public symbols are indexed in
[Definitions](contracts/NGB.Platform.Definitions.json),
[Metadata](contracts/NGB.Platform.Metadata.json),
[Persistence](contracts/NGB.Platform.Persistence.json) and
[application services](contracts/NGB.Platform.Application.Abstractions.json).

An `IDefinitionsContributor` registers a stable catalog type with
`DefinitionsBuilder`. `CatalogTypeDefinitionBuilder.Metadata` supplies
`CatalogTypeMetadata`; `TypedStorage<TTypedStorage>` declares the storage adapter;
`AddValidator<TValidator>` registers an `ICatalogUpsertValidator`. These declarations
do not create SQL tables or register every implementation in DI automatically.

Register the base contributor before contributors that call `ExtendCatalog`.
An extension adds a storage binding or validators to the same identity; it cannot
replace an existing metadata object. Duplicate catalog codes are rejected
case-insensitively, missing metadata is invalid and extending an unknown code is
an error. Repeating the same validator type is deduplicated. Treat metadata
changes as coordinated application definition/migration changes, not as a second
metadata assignment from an extension.

## Required storage registration

Every catalog with `CatalogTypeMetadata.Tables.Count > 0` requires an
`ICatalogTypeStorage` registration, including HTTP-only catalogs with a single
head table. Register the adapter in the provider project with the same
`CatalogCode` as the metadata. A reader, validator or migration cannot satisfy
this requirement. Check that `ICatalogTypeStorageResolver.TryResolve(catalogCode)`
returns the adapter in the application scope. Schema validation fails before
CRUD tests if the registration is missing.

For a simple PostgreSQL head, follow the
[scoped provider registration](../examples/equipment-inspection/EquipmentInspection.PostgreSql/EquipmentPersistence.cs).
Add a separate `AddScoped<ICatalogTypeStorage>` factory for each catalog.
Construct `PostgresHeadCatalogTypeStorage` with the application's scoped
`IUnitOfWork`, the catalog code, physical head table and columns.
Use [named DraftString arguments](persistence.md#draftstring-parameters).
The second argument, `parameterName`, is a SQL binding. Give each column a
distinct name matching `^[a-z_][a-z0-9_]*$`. Pass any draft text as `prefix`.

```csharp
var display = PostgresHeadCatalogTypeStorage.Column.DraftString(
    columnName: "display", parameterName: "display", prefix: "Item-");
```

Choose draft values that satisfy required fields, length limits and uniqueness
constraints, including the formatted GUID. Keep SQL in the provider project and model
tables, keys, indexes and relationships in an immutable application migration.
Keep Definitions and Runtime independent of PostgreSQL. Reuse the application
transaction so typed writes and audit remain atomic.

Schema validation requires the adapter for both creation paths.
`ICatalogService.CreateAsync` validates the request, creates a header through
`ICatalogDraftService.CreateHeaderOnlyAsync` and writes the metadata head in
its transaction without inserting a placeholder row. Trusted orchestration
using `ICatalogDraftService.CreateAsync` calls
`ICatalogTypeStorage.EnsureCreatedAsync` to insert the draft row. The storage
interface requires an active transaction and supplies no user authorization.

## Schema validation and CRUD

Use PostgreSQL `text` for `ColumnType.String`, including fields with `MaxLength`.
The SDK schema validator rejects `varchar(n)` for that logical type. Use a
`CHECK (char_length(column) <= limit)` for a database length limit and validate
input through the application validator for HTTP 400. After migration and Setup,
call `await host.ValidateCatalogSchemaAsync()` on the Equipment Inspection test
host before exercising CRUD. It runs `ICatalogSchemaValidationService.ValidateAllAsync()`
and awaits disposal of its DI scope. For other hosts, see
[schema validation](persistence.md#typed-schema-validation-and-posted-document-guards).

`manageTransaction: true` owns the service transaction. Use `false` only when
joining an already active application unit of work. A failure in that outer unit
must roll back header, typed row and audit together. Marking a catalog for deletion
is a soft-delete lifecycle; it does not mean calling the provider's physical
`DeleteAsync` or discarding historical references.

Use `ICatalogService` for the application boundary and
`IAuthorizedCatalogReadService` for authorized read integrations. A repository or
raw provider reader is not an authorization boundary. Validate invalid payloads,
duplicate identifiers, missing parents and parent changes where supported by the
chosen metadata; never infer hierarchy support merely from a field named ParentId.

`ICatalogUpsertValidator` receives `CatalogUpsertValidationContext` with the type,
ID, create/update flag and effective fields. For partial updates, these fields
combine saved values with supplied changes. Register the concrete validator in
DI and expose the same scoped instance as `ICatalogUpsertValidator`, then declare
it through `AddValidator<T>`. Startup validation checks the binding and matching
`TypeCode`; merely naming a class in a definition is insufficient. Propagate
cancellation and throw a field-oriented validation exception before mutation.

The service converts JSON values to the declared column types before invoking
this validator. For a string column, a numeric JSON value such as `42` reaches
`context.Fields` as the string `"42"`. The context contains effective typed values,
not the original JSON token kinds. Validate required content and application
limits on those values; a `value is string` check does not establish that the
caller supplied a JSON string. Do not add HTTP rejection expectations for raw
JSON token kinds unless a separate public boundary actually enforces them.

Validate application string limits for both create and update; metadata maximum
length and a SQL column constraint do not by themselves guarantee an HTTP 400.
For a unique business code, combine a database unique constraint with the public
PostgreSQL exception mapping so concurrent requests cannot both commit that code.
A preliminary existence check alone is insufficient. Verify duplicate create and
update responses, simultaneous creates and preservation of the existing records.
For a refused duplicate, read the original by ID and check that the attempted
changes are absent. Derive [filtered counts](testing.md#rejected-writes-and-filtered-counts)
from the records matching each query before the refusal.

The equipment example's application-owned validator requires a nonempty,
single-line printable name. It permits Unicode and literal markup; output
encoding remains a UI responsibility. Its extension preserves all base metadata.
The real HTTP tests verify invalid create/update rejection, unchanged saved state
and audit, and a partial update using the existing name. They also verify failed
startup after deliberately removing the declared validator's DI registration.

The [equipment example](../examples/equipment-inspection/README.md) contains a
minimal catalog definition, provider storage and migration. Its current acceptance
scope is documented there; do not treat it as evidence for every catalog feature.

Its lookup case verifies filtering, an explicit result bound, exclusion of marked
records and refusal without catalog-view permission. The typed-draft case reads
the real generated head through the API, then forces a failure after a second
typed insert inside an outer transaction. Neither that record nor its audit is
visible afterwards. These tests do not imply catalog hierarchy, arbitrary custom
parts or uniqueness rules absent from the example's metadata and migrations.

For UI, inspect the public metadata contracts and use the shared UI export surface.
Test create, read, update, list/filter and rejected access through the actual API,
then assert persistence after restarting the host. Include an active administrator
with no linked platform user and an ordinary user with limited permissions.

## List search and lookup

Choose the query parameter and response type together. URL-encode the search
term with `Uri.EscapeDataString` when building a request in C#.

| Request | Response |
| --- | --- |
| `GET /api/catalogs/{type}?search=Bench&includeTotal=true` | `PageResponseDto<CatalogItemDto>` with matching records and an exact total |
| `GET /api/catalogs/{type}/lookup?q=Bench&limit=10` | `LookupItemDto[]` with matching IDs and labels |

On the list route, `q` is treated as a field filter. A catalog without a
filterable field named `q` returns HTTP 400 for that request. To check that a
rejected write left no matching records, use `?search=` and assert that a
successful page response has empty `Items` and a zero `Total` with
`includeTotal=true`. The [catalog HTTP tests](../examples/equipment-inspection/EquipmentInspection.IntegrationTests/CatalogCompositionTests.cs)
exercise both routes with the same term.

## Catalog parts and trusted hierarchy queries

Declare a part table with `TableKind.Part`, a stable `PartCode`, a `catalog_id`
owner column and explicit scalar columns. The application migration owns its
foreign keys and constraints. Payload parts use the logical part code; provider
read/write ports use the physical table name. For updates, an omitted part stays
unchanged, a supplied part replaces its rows, and an empty row list clears it.
The service transaction includes the head and parts. An insert failure after
deleting previous part rows must roll everything back. Define an ordinal column
when stable line order matters. JSON columns are not ordinary editable part cells.

`CatalogPartsHierarchyTests` verifies these rules through HTTP for both
administrator identities, including a duplicate ordinal that leaves the saved
head and rows intact and refusal for an ungranted reader. Its extra catalog tables
are isolated test setup; ship real application changes as immutable migration
resources through the normal migrator.

`ICatalogReader.GetActiveDescendantIdsAsync` and `HasParentChainViolationAsync`
are trusted provider query helpers over explicit head metadata and a configured
parent column. The example verifies descendant sets, duplicate roots, cycle and
depth detection and cancellation. These helpers do not automatically install
a parent validation policy or authorize a hierarchy HTTP endpoint. Application
validation must check parent existence/type and reject unwanted parent changes.
If concurrent reparenting is allowed, design and verify its transaction/locking
policy separately; a preliminary chain query alone does not prove that invariant
under concurrent writes. The descendant helper excludes physically deleted
registry rows; do not infer a policy for deletion marking from its name.
