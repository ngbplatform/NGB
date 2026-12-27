---
name: ngb-documents
description: Explain standard NGB document posting or implement document definitions, validation, actions and register effects in an application.
---

## Standard Post

Standard Post requires a registered Accounting, OperationalRegisters or
ReferenceRegisters handler. After validation, a handler that emits no records
can move a Draft to `Posted` with no register movements. If all handlers are
absent, automatic registration omits Post. If the application explicitly exposes
the action anyway, executing it returns `doc.posting.handler.not_configured`. The
document stays in `Draft` and its effects stay unchanged.

An empty RR posting handler is not a guaranteed lifecycle callback: Unpost skips
it when the document has no RR write state. Never put dependency guards there.
Read [withdrawal boundaries](../../../ai/vendor/references/documents.md#withdrawal-and-dependent-documents)
and [visible flow relationships](../../../ai/vendor/references/documents.md#visible-document-flow).

## Implementing a document

1. Read [document contracts](../../../ai/vendor/references/documents.md). Inspect the installed
   `NGB.Platform.Definitions` and application definitions, validators and storage.
2. Define head/part metadata and an immutable migration. Keep fields nullable where
   incomplete Drafts are valid; attach business completion checks with
   `AddPostValidator<T>()`, not an unconditional draft check.
   Map `ColumnType.String` to PostgreSQL `text`, including bounded fields; use a
   `CHECK` for the database length limit. `varchar(n)` fails SDK schema validation.
   For bounded text, metadata `MaxLength` does not enforce the Draft HTTP limit.
   Implement both methods of `IDocumentDraftPayloadValidator` in Runtime and
   register it by that interface in DI. Follow the linked reference's
   [payload validation example](../../../ai/vendor/references/documents.md#draft-text-limits).
3. Choose effects according to the application's business rules. For a workflow
   with no register movements, bind the empty handler in Definitions and register
   its implementation in DI. Let the standard action validate and change status.
4. Route interactive actions through the authorized action dispatcher. Preserve
   [visible Document Flow](../../../ai/vendor/references/documents.md#visible-document-flow)
   for each persisted business reference. Exercise manual creation, replacement
   and clear as well as derivation, then follow a complete chain in the browser.
   For those actions preserve
   idempotency keys, expected versions and the existing action availability rules.
   Reload the version after Draft saves. Check the registry date explicitly:
   generic payload dates are not automatically bound to it in 3.5.0, and generic
   save has no expected-version check. Read the documented limitations first.
5. Test incomplete Draft, invalid Post, valid Post, retry, concurrent change and
   unauthorized action against the actual service/API path. Assert the resulting
   effects and preserved history independently of implementation details.
   For replay, use `InspectionRequests.AssertEquivalentJsonAsync` from the example
   to compare the complete response even when object properties change order.
   When adding a Post requirement, update `CompleteInspectionPayload` for backend
   tests and the Playwright inputs in `web/tests/e2e/inspection-post.ts` for browser
   forms and API setup. Exercise both the document editor and workflows that post
   an inspection as a prerequisite. Preserve explicit incomplete Drafts and frozen migration
   setup; do not fill required fields automatically in generic HTTP/action helpers.
   Validate the migrated physical schema against metadata before lifecycle tests;
   follow [schema validation](../../../ai/vendor/references/persistence.md#typed-schema-validation-and-posted-document-guards).
6. Run `node infrastructure/ngb.mjs validate --profile build`,
   `node infrastructure/ngb.mjs test` and
   `node infrastructure/ngb.mjs test --profile integration`.

Done means the requested lifecycle and effect outcomes are proven. A validator
unit test alone is not evidence of persistence, authorization or successful Post.

Apply the [business outcome checks](../../../ai/vendor/references/business-outcome-checks.md)
and the named-outcome browser gate before claiming the generated workflow complete.

Validate the business scope of every persisted source and exercise dependencies after a later completed cycle.
Follow [server acceptance](../../../ai/vendor/references/server-acceptance.md).

For a custom Print action, register the embedded workbook in the assembly that owns the document. Bind the existing saved record and its lookup labels. See [document output and direct references](../../../ai/vendor/references/documents.md).
