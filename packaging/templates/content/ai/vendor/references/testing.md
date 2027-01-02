# Verification profiles and evidence

Use the application's own `node infrastructure/ngb.mjs` entry point. `doctor`,
plain `validate`, `ai status` and sync preview inspect configuration/data without
executing application builds or tests. `validate --profile build` executes trusted
project tooling and inspects resolved dependencies and managed metadata.

`test` defaults to unit tests. `test --profile integration` runs backend integration
suites; `test --profile e2e` runs browser workflows; `test --profile all` requires
unit, integration and browser suites. Required missing/skipped checks fail.
Unit tests include frontend browser-component prerequisites where configured.
The CLI collects backend TRX/Cobertura and frontend/browser discovery evidence.

For the official starter, the combined backend gate requires every compiled
production source to appear and achieve 100% lines, branches and methods. The
frontend requires 100% lines, branches, functions and statements per file. Only
audited declaration/generated-code exclusions apply. Do not remove discovered
files, suppress a reachable branch or accept an empty report to reach a threshold.

Use `.ngb/reports/<run-id>/report.json` and its referenced report hashes. Source
inputs must remain unchanged during a run. Record actual suite counts and failures;
passing a build does not prove startup, data migration or business correctness.

For application-owned generators, list exact outputs in `frontend.generatedFiles`
in `ngb.config.json`, relative to `frontend.path`. Use `src/generated/` for
TypeScript, JavaScript, Vue and styles or `public/generated/` for CSS and SVG.
Keep the generator, source schema, tests and configuration as inputs. Without
declared outputs the CLI performs a single frontend build. With declarations,
`execution.generated` requires the same hashes after a clean frontend install
and build without the outputs. Inspect `absent` and `different`. For
`execution.inputs` failures, inspect `changes.added`, `changes.modified` and
`changes.removed`. Keep generated source in the coverage inventory.

Child tools receive an isolated environment with explicit runtime paths and
caches. Standard `HTTP_PROXY`, `HTTPS_PROXY`, `ALL_PROXY`, `NO_PROXY` and lowercase
equivalents are retained for network transport. Proxy URLs must be bounded origins
without paths, queries or fragments; HTTP(S) is supported, and `ALL_PROXY` also
accepts SOCKS5/SOCKS5H. Embedded proxy authentication is accepted only for the
loopback hosts `localhost`, `127.0.0.1` and `[::1]`, for native sandbox transport.
Proxy user/password values are redacted from subprocess diagnostics. `NODE_USE_ENV_PROXY=1` is retained only
when a nonempty proxy is present. Separate API tokens, deployment connections
and package-registry overrides are not inherited. Proxy settings do not replace
the evaluator's native network restrictions or authorize access to a deployment.
An agent sandbox may protect `.agents` even when ordinary application files are
writable. Installing/updating managed skills needs permission for the application
skill directories. Codex can use a scoped write grant for those directories.
Claude Code's native Bash sandbox protects `.claude/skills` even when `allowWrite`
covers it; that mode cannot commit a coordinated Kit upgrade. Run the reviewed
target CLI command from your own terminal when the client blocks this operation.
Do not disable the sandbox or grant access to unrelated configuration just to
install skills. A failed upgrade must retain its error and transaction/recovery
evidence. See the clients' [filesystem permissions](https://learn.chatgpt.com/docs/permissions)
and [protected paths](https://code.claude.com/docs/en/sandboxing#protected-paths).

`certify --profile external-application` also requires its performance evidence;
an incomplete certification profile must report NOT READY.

Kit capability acceptance binds a declared source to its actual test runner and
raw report hash. Backend cases use the full TRX test name. Browser cases use a
canonical JSON array of the Playwright project name, any nested describe titles,
and the test title; the source path is checked separately against the packaged
example. An unnamed project uses an empty first string. Aggregate browser counts
alone cannot certify a named capability. Missing cases, another project, an
unpackaged file, changed reports, retries or skips cause refusal. A failing
independent example does not receive a passing capability certification.

The versioned `starter-http-v1` workload uses k6 1.2.2 against the owned test API.
Each of three repetitions warms up 20 iterations, then runs four virtual users
with 50 iterations each. Each iteration reads roles and the main menu as a test
administrator. Both routes must complete exactly 200 measured requests per
repetition, return successful JSON, have no failures and meet p95 below 500 ms and
p99 below 1000 ms. These initial budgets precede measurements; they are not a
historical comparison. `performance-plan.json` records the workload, hashes and
runner hardware before execution; per-repetition evidence records measured values.
This profile covers starter HTTP reads. Add separate acceptance and load workloads
for application business behavior, data volumes and query budgets.

Integration/E2E use test-only credentials and disposable services. The CLI owns
the browser environment and cleans it after success, failure or handled
cancellation. It verifies ownership before removing containers, networks or
volumes. Never attach an existing application database or use deployment `.env`.
Before provisioning, the CLI writes a private ownership receipt under
`.ngb/test-runs/<run-id>/`. After an abrupt controller kill, inspect
`node infrastructure/ngb.mjs recover --resources`, then use the same command with
`--apply` to remove that application's owned resources and staging files. Recovery
requires the original host and application path, and refuses live owner/provisioner
processes or mismatched Docker ownership. If the controller died before recording
the provisioner PID, inspect that process manually; recovery must not guess that
provisioning has stopped. A reused live PID also causes a conservative refusal.
Receipts contain no credentials; the private staging directory contains only
disposable test credentials and is removed with its resources.

Define business outcomes independently of implementation: known totals, version
conflicts, retries, rollback and unauthorized calls. Verify real API and provider
behavior before making persistence or security claims. Freeze performance workloads,
runner identity and tolerances before measuring them; separate tooling timings,
query counts, volume tests and live load results.

When a document gains a Post requirement, update the positive test data as well
as its new validation tests. The example's `InspectionRequests.CompleteInspectionPayload`
is the shared valid input for lifecycle, batch posting, reporting and typed-storage
guard tests; `CreateCompleteInspectionAsync` uses it too. Keep the generic
`Payload`, `PostAsync` and action helpers transparent: they must not silently add
fields that would conceal invalid input. Explicit incomplete Drafts, validation
cases and frozen migration-baseline records retain their own inputs.
In Playwright, `web/tests/e2e/inspection-post.ts` supplies the text fields for
both `fillInspectionForPost` in the editor and `completeInspectionPayload` for
API setup. Update those values when a text field becomes required for posting.
Run both the Draft-to-Posted workflow and the Work Center withdrawal scenario.
The latter posts through the editor before checking notifications in another tab.
Search all successful Post paths, including tests outside the document's named
test class, and run the affected regression classes. A guard or report test that
fails while creating its setup has not exercised the invariant it claims to test.

Compare JSON responses by values, not serialized text. An idempotent action replay
may read its stored result from PostgreSQL `jsonb`, which can reorder object
properties. Use `InspectionRequests.AssertEquivalentJsonAsync` or deserialize and
compare typed fields; `JsonElement.DeepEquals` ignores object property order while
still checking values, missing members and array order. Keep explicit assertions
for status, version and side effects. Do not require byte-for-byte response equality
unless the public contract explicitly promises it.

Keep negative HTTP cases individually identifiable through parameterized tests or
an assertion message containing a synthetic case name. Derive expected statuses
from the installed public behavior rather than assuming all invalid inputs map
to 400. Record unsupported error mappings explicitly, as for
[composable report date parameters](reporting.md#parameters-and-authorization-test-setup).
Such a characterization test documents current behavior; it does not establish
that an unmet application requirement has been implemented.

Vitest Browser Mode uses native ESM caching. `vi.resetModules()` does not make a
second import of the same startup module execute its side effects again. For
bootstrap tests, import `startApplication` from `src/bootstrap.ts` and call/await
it for each case, including parameterized cases. The example and starter keep
`src/main.ts` as the one-time browser entry point and test that entry separately.
Use a pending promise only when proving an intermediate state such as waiting
for access loading; await completion before the test ends. Reset mock state per
test. Do not repair a missing second startup by increasing waits or by adding
arbitrary query strings to imports.

Give browser-created lookup records distinct names for each repeated scenario.
For a view-only editor, wait for the saved field value and assert that Save is
disabled. Check [API metadata](#authenticated-playwright-requests) separately
from the UI when the landing page and editor load the same endpoint. When a
test must observe the browser's own request, register the wait before the
triggering action and consume the body before leaving that page.
Keep exact-match selectors and assert both the displayed numeric value and the
saved API payload. If input is intermittent, retain the failing report and record
the affected field's input events; a successful repetition alone does not identify
the cause or turn the original failed candidate into a passing one.

## Rejected writes and filtered counts

For a write that must leave data unchanged, capture the saved records and the
result of the exact query before the request. After the refusal, repeat that
query and compare IDs, values and totals. A filter that only matches a new value
from the refused request must still return zero results. A filter that also
matches existing data must keep its original matches. Request `includeTotal=true`
when checking a paged total.

For [catalog list search and lookup](catalogs.md#list-search-and-lookup),
use `GET /api/catalogs/{type}?search=...&includeTotal=true` for the page
and `GET /api/catalogs/{type}/lookup?q=...` for suggestions. Check the HTTP
response before counting matches. A 400 response cannot prove an empty result.

Use a successful write as a positive control for the same filter. The
[catalog parts tests](../examples/equipment-inspection/EquipmentInspection.IntegrationTests/CatalogPartsHierarchyTests.cs)
check that a rejected create leaves the proposed name absent, then find the
saved ID after a corrected retry. For concurrent writes, count successful
commits and match the returned IDs to the persisted records.

When execution is unavailable, trace each assertion through the setup, the
accepted and rejected requests, and the filter it actually uses. Report the
tests as unexecuted.

## Test identities

Create test identities and initial role links before their first request. To test
changing an existing user's access, use the public user/role management API: it
updates access versions as well as assignments. Direct repository setup does not
reproduce that invalidation contract after permissions have been cached. Prefer
separate fresh identities for independent positive/negative administrator cases,
and keep role codes unique within the test database. Administrator behavior must
still be based on registered codes, including after a display-name change.

In the Equipment Inspection example, the default host seeds the accounts listed in
`TestIdentity.Users`. `Administrator` has the trusted Keycloak role. For the linked
administrator case, pass `TestIdentity.Users.ApplicationAdministrator` to `InspectionHost.LinkUserAsync`
with `InspectionHost.AdministratorRoleCode`. Use `Imitator` for a role with only the
administrator display name and `Reader` for an ordinary caller. Pass the same
username to `CreateClientAsync` and to any subsequent `DeactivateUserAsync` call.

`LinkUserAsync` links an existing realm subject to a platform user and role. To
use a custom username, construct `new TestIdentity(additionalUsers: [username])`,
await `identity.StartAsync()`, then start `new InspectionHost(activeIdentity: identity)`.
Dispose the host before the identity. `TestInfrastructureTests` exercises this setup.

For a new browser identity in the disposable Equipment Inspection realm, use
`POST /api/security/users` with a unique email, nonempty `firstName` and
`lastName`, and the role IDs needed by the test. `displayName` does not fill
either profile field. `requirePasswordUpdate: false` controls the password
change prompt only. Keep the run-specific password out of logs and reports.

Sign in from a fresh browser context. Match the `userId` and `authSubject`
returned by `GET /api/security/me/access` to the created user before testing
their permissions. If that request never arrives, inspect the login page.
Keycloak can pause at **Update Account Information** until required profile
fields are filled. The [first sign-in test](../examples/equipment-inspection/web/tests/e2e/search-and-dependencies.spec.ts)
exercises this flow with a user created without any roles.

## Authenticated Playwright requests

The application adds its bearer token to API requests. Playwright's
`page.request` shares the browser context's cookies, but it does not run the
application's HTTP client. A visible shell alone cannot authenticate a direct
API call.

Use the [shared signIn helper](../examples/equipment-inspection/web/tests/e2e/browser.ts)
from each actor's own browser context. It reads `GET /api/security/me/access`
during login and returns `{ origin, headers, access }`. The `access` value is
the parsed `CurrentAccessDto`. Pass the actor's headers on every protected
request, including setup, access checks, writes and readback.

For a user with view-only access, wait for the saved value before checking
whether Save is disabled. This avoids passing while the editor is still loading.

```ts
const { origin, headers, access } = await signIn(reader, username)
const metadata = await reader.request.get(`${origin}/api/catalogs/${catalogType}/metadata`, { headers })
expect(metadata.status()).toBe(200)
const { capabilities } = await metadata.json()
expect(access.isBootstrapAdmin).toBe(false)
expect(capabilities).toMatchObject({ canEdit: false })

await reader.goto(`${origin}/catalogs/${catalogType}/${recordId}`)
await expect(reader.getByRole('textbox', { name: fieldLabel, exact: true })).toHaveValue(savedValue)
await expect(reader.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
```

The landing page can still be loading the same metadata when the test opens
the editor. A URL-only `waitForResponse` can match the earlier request, and
Chromium can discard its body during `goto`. For a read-only user with view
access, the [attachment test](../examples/equipment-inspection/web/tests/e2e/inspection.spec.ts)
reads the API result before navigation and checks the actual editor separately.

Keep these headers local to that actor and the test API origin. Never log
them, attach them to reports or set them globally on the browser context.
For a permission denial, assert the exact status. The
[two-context test](../examples/equipment-inspection/web/tests/e2e/inspection.spec.ts)
checks the same endpoint without credentials (401), with a signed-in reader
(403) and with the administrator (200).

## Communications

Capture MIME in a local fixture and compare the downloaded XLSX with every transmitted copy. Require 100% backend and frontend coverage.
See [outbound communications](communications.md).
