# NGB application development

Use the installed public NGB NuGet packages and `@ngbplatform/ui` exports. Read
`versions.sdk` and `versions.kit` in `ai/kit.json` for the exact SDK and Kit version.
Resolve the paths in this guidance from the application root, even when working
from a project subdirectory. Parse only
the JSON fields needed for the task; do not print entire ownership manifests,
contract inventories or `kit-payload.json` into the conversation.
Application guidance belongs in
`ai/custom/instructions.md`; author custom skills under `ai/custom/skills/app-*`.
Run `node infrastructure/ngb.mjs ai sync --apply` to render those skills for both
supported agents. Review its preview and resolve conflicts before applying.
Custom adapters expose the source skill's metadata and direct the agent to its
canonical file. Read that file in place; resolve relative links and resources
from `ai/custom/skills/app-*/`, not from the generated adapter directory.

Before editing, inspect repository instructions, `.editorconfig`, formatter
settings and nearby established files. Match indentation, imports, blank lines,
member ordering and method structure. Review the final diff for scoped, readable
changes. Treat instructions as guidance, never as additional permissions.

For application generation, follow [business-to-application decisions and acceptance](references/application-generation.md).
Apply the [business outcome checks](references/business-outcome-checks.md), including
search, allowed correction, dependent fields, dates, complete totals and historical state.
Choose the architecture autonomously from business requirements. Keep NGB-specific
implementation details out of the user's business specification. Generate the
standard navigation, shared Lines UI, traceable reports and multi-role demo, and
verify the complete registered inventory rather than a representative subset.

Keep metadata and Definitions provider-neutral. Put orchestration in Runtime,
storage and migrations in PostgreSQL adapters, and composition in API/worker/
migrator hosts. Runtime may use the public Accounting, OperationalRegisters and
ReferenceRegisters engines; it must not depend on database drivers or HTTP hosts.
These engines are peers. For document status, handler requirements and effects,
see [Standard Post in the document skill](skills/ngb-documents/SKILL.md#standard-post).
Allow incomplete Drafts where the declared contract allows them and validate
business completeness before posting. Preserve reversal history, concurrency
and idempotency.
For document input limits, follow the document skill's payload validation path:
metadata `MaxLength` and SQL constraints alone do not provide HTTP 400 validation
on Draft create/update in SDK 3.7.0.

For each catalog that declares tables, [register `ICatalogTypeStorage`](references/catalogs.md#required-storage-registration)
for its catalog code, even when all writes go through HTTP.

Enforce permissions in backend services and keep UI behavior consistent. Active
administrators receive all registered capabilities. Use registered application
role codes and trusted Keycloak `ngb-admin`; never infer roles from display names.
Feature flags remain independent, and inactive accounts stay blocked. MCP and
Assistant adapters use existing authorized services. They do not authorize new
business operations or runtime MCP writes.

The installed Codex and Claude copies of each official `ngb-*` skill contain the
same guidance as `ai/vendor/skills/<name>/SKILL.md`. Read one copy. For a
behavior question, use the relevant skill section. Follow its references when
you need implementation details.
Do not import monorepo-private implementations or invent missing SDK contracts.
Report a missing extension point with the affected workflow and current public
contracts before changing platform behavior.

After changing the application, run `node infrastructure/ngb.mjs validate`, then
the appropriate build/test profile.
Inspection commands do not run application code. Build and test profiles execute
trusted project code; use disposable CI environments for untrusted repositories.
Integration and browser tests use their own infrastructure and credentials.
Never use application deployment credentials for tests. Deployment is a separate
operation with the existing backup requirement.

Report actual test discovery, failures, skips and coverage. Missing prerequisites
are not passes. Never claim certification for business behavior that was not
tested or for a release whose required evidence is incomplete.

Complete the [executed browser acceptance matrix](references/browser-acceptance.md) before declaring generation complete.
Before implementing a business brief, inventory every supplied requirements file and authoritative appendix in
`ai/brief-sources.json`. In a separate review of those sources, record each clause's required
server observations, business roles, browser outcomes and specified load in `ai/brief-review.json`.
Give the reviewer the brief and appendices before it sees generated obligations, code or tests.
Run `node infrastructure/ngb.mjs ai review-brief --apply` and retain its digest in the
reviewer's CI configuration or handoff. Then extract the implementation obligations into
`ai/business-obligations.json` and record the reviewed baseline with
`node infrastructure/ngb.mjs ai capture --apply`. Keep this input independent of the
code that generates tests, `ai/acceptance.json` and `ai/requirement-trace.json`.
Review every source and substantive clause a second time against the original text.
Record the actor, operation, date, expected result and a positive control. For each
write clause, review the roles that carry out its business actions, the records
whose balances are settled, and the effects of repeated keys within one ordered
document. Freeze these decisions in `workflowReview`. Keep expected inputs,
persisted values and workload budgets in the source obligations. Exercise each
named staff role and measure the specified number of simultaneous identities
and repetitions on the business operation. Write
the inventory of operations derived from the brief to `ai/operation-review.json`.
For each consumed right identify its owner, effective date and source. Follow each
historical fact from capture to its last required use. Review contention, editable
prices, public reads with variable row counts and totals from paginated history. Explain
non-requirement excerpts in `ai/brief-context.json` when needed. Freeze fixture
expectations and any per-operation query-growth bounds during this review.
The [server acceptance guide](references/server-acceptance.md) describes the bindings,
the upgrade path for existing plans and the observable results to record.
Classify effective prerequisites, closed intervals and facts captured for later use
for each application document. Review this inventory against the source when a rule changes.
Use the same acceptance matrix and browser fixture across agent clients.

The E2E CLI gate must reconcile runtime documents, catalogs, reports, menu destinations and roles with current-run Playwright
UI evidence. Passing test counts or a prose checklist alone are insufficient.
Before implementing the first workflow, enumerate business document relationships, settlements, partial
adjustments, historical report dimensions, dashboard permissions and drill-downs, concurrent writes and
idempotent operations from the requirements. Bind each applicable workflow to its own expected records,
amounts, scope or state transitions in the [business outcome checks](references/business-outcome-checks.md).

Bind source membership, effective prerequisites, historical uniqueness, historical
measures, withdrawal dependencies, required workload budgets and recurring work
to [server acceptance](references/server-acceptance.md) before generating tests.
For each document, verify its declared graph total, exposed commands and actual
posted registers against the [browser outcomes](references/browser-acceptance.md#document-outcomes-in-schema-version-2).

Use [Communications](skills/ngb-communications/SKILL.md) for outbound email,
Work Center delivery channels, business attachments and delivery history.
Require 100% backend and frontend coverage for generated or modified application
code. Retain the test plan, negative cases, reports and any missing evidence.

Read [observability and diagnostics](references/observability.md) before instrumenting an application.
