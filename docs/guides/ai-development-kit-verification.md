# Verify an application with AI Development Kit

The application CLI checks project declarations, installed Kit content, builds,
tests, coverage and a starter HTTP load profile. Use these checks after changing
application code, adding projects or upgrading the SDK and Kit.

Start with the [AI Development Kit guide](ai-development-kit.md) for installation,
agent setup and file ownership. Run the commands below from your application root.
When calling the CLI from elsewhere, pass `--app /absolute/path/to/application`.

## Prerequisites

| Check | Requirements |
| --- | --- |
| `validate`, `ai status`, `ai sync` preview | Stable Node.js 26.x and the application files |
| `doctor` | Stable Node.js 26.x, npm 11.20.0 or later and .NET 10. Docker availability is reported separately. |
| Build and unit tests | The same Node.js and npm versions as `doctor`, the .NET 10 SDK and Chromium for frontend component tests |
| Integration tests | Build prerequisites and a running local Docker engine |
| Browser tests | Build prerequisites, Docker Compose and Chromium |
| Application certification | All test prerequisites and the supported k6 executable |

The CLI checks the active Node.js runtime against `>=26 <27` before creating
or upgrading an application. Upgrade preview, apply and build profiles also
check npm independently. Run `doctor` to inspect `tools.node` and `tools.npm`.
Help and recovery remain available if either check fails.

Build profiles use `npm ci --strict-allow-scripts`. Review the application's own
install hooks before running a build. Each dependency with an install script
needs a decision in `web/package.json` under `allowScripts`. A missing decision
stops the build. See [application upgrades](../architecture/external-app-upgrades.md#install-scripts)
for the review procedure.

Profiles verify that source and dependency inputs stay unchanged throughout
the run. Keep temporary hook logs in a cache directory such as
`web/node_modules/.cache` and build output in `web/dist`. Writing new files
alongside the sources can fail `execution.inputs` even when the build succeeds.
[Declare reproducible frontend outputs](#generated-frontend-files) if your
install or build scripts generate source files.

The CLI installs the declared Chromium version for unit/browser profiles. Package
restore and browser installation can require network access. Platform certification
uses Node.js 26.13.1, .NET SDK 10.0.401 and k6 1.2.2. Keep the
application's SDK and lockfiles aligned with its installed release.

Test profiles provision disposable resources with generated credentials and
loopback endpoints. They do not need a deployment `.env`. Build, test and
certification commands execute project code and tooling; inspect an unfamiliar
application before running them in an environment with valuable credentials.

## Choose a check

| Command | What it checks |
| --- | --- |
| `doctor --format json` | Application declarations, installed versions and available tools |
| `validate` | Kit integrity, versions, package sources, project roles, layers and test inventory |
| `validate --profile build` | Locked restore, backend/frontend builds, resolved dependencies and managed metadata |
| `test --profile unit` | Declared backend unit tests and frontend component tests with discovery and coverage reports |
| `test --profile integration` | Declared backend integration suites against disposable services |
| `test --profile e2e` | Browser workflows against an isolated application deployment |
| `test --profile all` | All three test profiles and combined backend source coverage |
| `certify --profile external-application` | All test profiles plus the starter HTTP load checks |

`test` defaults to the `unit` profile. Each execution profile validates and builds
the application before running its tests. A failed prerequisite is recorded in
the result, and dependent checks cannot count as successful.

For an initial check, run:

```sh
node infrastructure/ngb.mjs doctor --format json
node infrastructure/ngb.mjs validate
node infrastructure/ngb.mjs validate --profile build
node infrastructure/ngb.mjs test --profile unit
```

Choose the affected integration/browser profiles during development. When you
need the complete application acceptance result, run this single command:

```sh
node infrastructure/ngb.mjs certify --profile external-application --format json
```

It already includes the unit, integration and browser profiles. Running all of
them immediately beforehand would repeat that work.

Static inspection reads project data without executing application assemblies,
build targets or package lifecycle scripts. The metadata helper used after a build
inspects managed files without loading or initializing application assemblies.

## Register projects and tests

`ngb.config.json` is application-owned. It identifies the solution, every project
and its role, the frontend path, backend unit/integration suites and the browser
configuration. Update it when adding a project or moving a test suite.

The CLI checks the declared inventory against the application. Missing tests,
undeclared projects and absent discovery reports fail the applicable checks.
Keep integration tests independent of deployment data, and include both successful
operations and expected refusal cases such as invalid payloads and denied access.

## Generated frontend files

If an existing `postinstall`, `prepare` or build script creates an API client,
list each output in the `frontend` section of `ngb.config.json`. Keep the
generator, its schema and the npm scripts in the application. The declaration
only names the outputs. It never supplies a command.

```json
{
  "frontend": {
    "path": "web",
    "generatedFiles": [
      "src/generated/api/client.ts",
      "src/generated/api/models.ts",
      "public/generated/theme.css"
    ]
  }
}
```

Paths are relative to `frontend.path`. Use exact portable file names, including
case and extension. Each entry must identify one of the following file types.

| Directory | Supported files |
| --- | --- |
| `src/generated/` | TypeScript, JavaScript, JSX, TSX, Vue, CSS and SCSS |
| `public/generated/` | CSS and SVG |

Subdirectories are supported. Use letters, digits, underscores and hyphens in
their names. Directory entries, wildcards, traversal, duplicate paths, tests,
configuration and dependency manifests cannot be declared. A sibling of a
declared file remains an input, even in the same directory. Git ignore rules
do not control verification. Omit `generatedFiles` or use `[]` for applications
without generated outputs.

Plain `validate` checks the declaration without running the generator. To
verify the actual results, run this command from the application root.

```sh
node infrastructure/ngb.mjs validate --profile build --format json
```

With outputs declared, the build, test and certification profiles perform one
extra frontend build. The CLI copies the verified inputs into a temporary
directory, omits the declared files and repeats the locked install and build.
Each file must exist in both builds and have the same SHA-256 digest. Keep hooks
repeatable. Create needed directories in the generator and avoid timestamps,
absolute machine paths and external side effects. An old file left on disk
cannot satisfy a missing generator.

Inspect the checks in `.ngb/reports/<run-id>/report.json`.

- `execution.generated` records both sets of hashes in `built` and `replayed`.
  Check `absent` and `different` for missing or inconsistent outputs. If the
  repeated build fails, inspect the command error.
- `execution.inputs` lists `changes.added`, `changes.modified` and
  `changes.removed`. Fix unexpected writes or concurrent edits and rerun.
  After the build, verified outputs must also stay unchanged through the tests.

Each executable source file remains subject to the existing coverage rules.
Applications without declared outputs keep a single frontend build.

## Coverage and load checks

The complete test/certification profile requires 100% backend lines, branches and
methods for each applicable source file. Frontend coverage requires 100% lines,
branches, functions and statements. Backend measurements are combined from unit
and integration suites. Only the CLI's recognized declaration/generated-code
exclusions apply; source discovery is checked alongside the percentages.

Coverage tells you which code executed. Add behavioral assertions for business
rules, persistence, permissions, concurrency and errors so that the tests also
establish the behavior your application requires.

The `starter-http-v1` load profile measures role and menu reads as a disposable
administrator. It runs three repetitions. Each repetition uses 20 warmup
iterations followed by four users with 50 measured iterations each. For each
route, acceptance requires exactly 200 measured requests, successful JSON,
zero failures, p95 below 500 ms and p99 below 1000 ms.

`performance-plan.json` records the workload, input identities and runner hardware;
the run retains each repetition's measurements. These budgets apply to the starter
routes. Define additional load scenarios for your own posting workflows, reports,
background work and realistic data volumes.

## Read the result

Build/test/certification reports are saved under `.ngb/reports/<run-id>/`. They
identify the source snapshot, dependency inputs, SDK/Kit versions, executed checks,
discovered tests and child report hashes. Changing inputs during a run invalidates
its result. Keep the current report and logs when diagnosing a failure.

Add `--format json` to receive structured CLI output. Checks use `passed`,
`failed`, `not-run` or `not-applicable`. Optional absence must be verified before it
can be `not-applicable`. A missing required tool, failed test or missing coverage
report cannot count as a pass.

| Exit code | Meaning |
| --- | --- |
| `0` | Successful command |
| `1` | Command/input error reported through the legacy text path |
| `2` | Failed or unexecuted required check, including structured input errors |
| `4` | Unresolved Kit ownership conflict |

Interrupted upgrades return `130` for SIGINT or `143` for SIGTERM.

Start with the first failed prerequisite in the JSON report. For a test failure,
open its saved TRX, frontend JSON or browser report and the corresponding log.
Skipped required tests and empty test discovery need investigation even if a test
runner exited successfully.

## Recover an interrupted run

For an interrupted file update:

```sh
node infrastructure/ngb.mjs recover
node infrastructure/ngb.mjs recover --apply
```

Inspect the preview before applying recovery. It validates the transaction's
backups and preserves conflicting edits made after the interruption.

For abandoned test resources:

```sh
node infrastructure/ngb.mjs recover --resources
node infrastructure/ngb.mjs recover --resources --apply
```

Resource recovery checks the original host/application, exited owner and
provisioner processes, and matching Docker ownership labels. Private receipts
remain under `.ngb/test-runs/`. If the recorded owner is still active, a PID has
been reused or provisioning ownership is incomplete, inspect the run manually
before removing resources. Keep recovery receipts until cleanup is complete.

## Application checks and platform release checks

`infrastructure/ngb.mjs certify` verifies the generated application's declared
tests and load profile. It does not launch Codex or Claude, publish packages or
deploy the application.

NGB maintainers separately run FULL Certification from the platform repository.
That process checks package compatibility, template creation, public SDK consumers,
persisted upgrades and Kit tooling/examples. The separate AI Kit Certification
checks Codex and Claude scenarios against the same package set. Full
platform Backend/Frontend tests and full coverage are run independently by the
maintainer. GitHub Actions builds and publishes packages without repeating those
local suites or agent evaluations.

An application developer only needs the checks appropriate to their application.
The maintainer's macOS arm64 agent evaluation harness is not required to use the
Kit on another operating system.
