# External consumer certification

The agreed design and acceptance requirements are in [implementation-brief.md](implementation-brief.md).
Use the [platform publishing runbook](../../packaging/PUBLISHING.md) for operator steps,
external account configuration and release requirements. Application users
start with [External applications and upgrades](../../docs/architecture/external-app-upgrades.md).
The executable matrix is [matrix.json](matrix.json); it contains exact versions,
five external-consumer profiles, four Kit profiles, 24 pre-publication gates and two
post-publication gates, infrastructure images and subsystem scope.

The approved [v3.4.0 release requirements](v3.4.0-release-requirements.md) retain
full platform and application regressions as manual maintainer checks, outside
FULL Certification, the AI Development Kit and GitHub Actions.
Readiness requires successful evidence for each mandatory gate of the assessed candidate.

Run from the NGB repository root on macOS/Linux or in WSL2, with Node and local
Docker Compose available. Packaging also needs .NET 10. Certification uses the
exact versions in [toolchain.json](toolchain.json): Node 26.13.1 and .NET 10.0.401.
When a host version differs, the runner downloads official archives, verifies their
published checksums and installs private copies under `artifacts/certification-tools`.
It does not replace system tools. Offline k6 tooling checks run in the prepared
Linux quality image on both macOS and Linux.
Profiles use ports 5180–5185 and must run sequentially on an otherwise unused host.
Every profile creates a new temporary consumer, private secrets and package extraction
directories. Download caches may be reused only within the same sealed candidate;
lockfile integrity checks and source mapping remain enabled. The clean-starter and
post-publication registry smoke always use fresh download caches too.
Disposable profile infrastructure is removed in `finally`; private diagnostics stay
in the reported temporary directory. Never upload those secrets or complete directories.
On failure, bounded container logs and status are saved before teardown under
`certification/diagnostics/<profile>/` in the candidate. Generated secrets are redacted;
These diagnostics remain local and are not uploaded to GitHub. Realm import files contain
environment placeholders and are readable by the container user on Linux. Secret values
remain in the private `.env` file.

## Run a new candidate

Stop any manually started starter that occupies ports 5180–5185 before running.
Keep source and configuration unchanged from sealing until certification finishes.
The following block creates a new candidate and stops at the first failed command:

```sh
ngb_candidate="artifacts/release-candidate-local-$(date +%Y%m%d-%H%M%S)"

(
  set -e
  set -o pipefail

  npm --prefix ui ci
  npm --prefix quality ci
  node quality/upgrade-certification/verify-source.mjs
  node ui/scripts/pack-platform-ui.mjs --local-candidate
  bash packaging/nuget/pack-platform.sh
  bash packaging/nuget/verify-platform-packages.sh
  node quality/external-consumer/release.mjs seal "$ngb_candidate"
  node quality/external-consumer/release.mjs certify "$ngb_candidate" \
    2>&1 | tee "${ngb_candidate}.log"
  node quality/external-consumer/release.mjs verify-candidate "$ngb_candidate"
)
```

Success ends with both `Release certify: passed` and `Release verify-candidate: passed`.
FULL Certification does not run platform/application Backend tests,
`npm run test:all`, framework component browser suites, or either full-coverage
script. The maintainer runs these independently. Certification neither imports
nor requires their reports and does not claim their coverage results. The manual
coverage thresholds remain 100%. MCP platform and vertical API tests are also
manual; the independent package-only MCP consumer remains a certification gate.

The npm archive must exist before NuGet template packing. `pack-platform.sh`
uses the pinned certification tools and Git commit timestamp, refreshes Kit package
identities after checking the public contracts, and packs the template and CLI.
It generates the template and CRM lockfiles from the candidate; review and commit
those changes before a release PR. In `platform-packages`, the NuGet job waits for
the npm job and downloads its validated archive by artifact ID before packing.
`seal` checks the public references against the built packages before creating
the candidate, so stale hashes are reported before infrastructure and test runs.

## Execution order

FULL Certification stops at the first failure and runs the following phases:

1. Host tool/settings checks, frozen upgrade-fixture integrity, Kit package parity,
   public references and Kit tooling tests. These
   checks run before container downloads/builds or integration scenarios.
2. Container/browser preparation, followed by Linux quality preflight: tooling and
   generated-helper tests, performance-tool type checking and metric tests. These
   are offline checks, not a live load run.
3. Template build and NuGet/npm API compatibility checks.
4. Compose, package-only MCP, independent-application and upgrade scenarios, including the Kit
   reference application and its capability acceptance.
5. Dependency Security checks current and upgraded graphs, followed by final
   evidence completeness and integrity verification.

The internal `--certification --preflight` quality mode writes
`quality-preflight.json` with hashes of tooling/performance reports for this candidate.
There is no later platform regression stage. Successful preflight checkpoints can
be reused after their identities and output hashes are verified. The standalone
`run-full-quality.sh` utility still runs tooling, offline performance, browser and
full coverage suites when explicitly invoked; FULL Certification never calls it.

## AI Kit Certification

From the repository root, run the 24 Codex/Claude scenarios against the current
local NuGet/npm package build with one command.

```sh
node quality/external-consumer/release.mjs certify-ai-kit
```

To run just one client's 12 scenarios, add `--client codex` or `--client claude`.
The two client runs have separate checkpoints and reports. Codex still uses
Claude for independent review. Finish with the command above to verify all 24
scenarios and write `certification/ai-kit/agents.json`. It runs only outstanding
work and makes no model calls when both sets of results are current.

Each command seals the packages in a new directory under `artifacts/` and prints
its path. To reuse an existing sealed candidate, pass its directory before or
after the client option. After a source change, omit the directory to seal the
new inputs. The runner checks source and package hashes, client versions,
executables and saved evidence before reusing a result.
See [agent execution and resume](../ai-devkit/README.md#real-agents-and-independent-acceptance).

## Resume after a failure

Before creating a candidate, `seal` compares the template package's complete content
file list and SHA-256 hashes with the current template sources, including README,
hidden files and lockfiles. It applies the template project's packaging exclusions.
A mismatch reports the affected paths and stops before creating the destination;
repack with `bash packaging/nuget/pack-platform.sh`, then retry sealing.

Sealing refuses to reuse an existing destination. Changing source, matrix, frozen
fixture or package bytes invalidates it. Start a new candidate after a source repair.
For a different candidate, pass a new, nonexistent directory as the final argument to
`release.mjs seal`, then pass that same directory to `certify` and `verify-candidate`.
Do not edit an old candidate or re-seal it under the same identity. After a transient
failure during certification, keep `ngb_candidate` set to that existing directory
and run the following. In a new terminal, set it to the path printed by the failed
run first. Reusing the same directory preserves successful FULL Certification
checkpoints:

```sh
(
  set -e
  : "${ngb_candidate:?Set ngb_candidate to the existing candidate directory}"

  node quality/external-consumer/release.mjs certify "$ngb_candidate"
  node quality/external-consumer/release.mjs verify-candidate "$ngb_candidate"
)
```

The bounded host/fixture/Kit preflight runs on every invocation, including resume.
Only after it passes does the runner prepare required container images and Chromium.
Docker pulls and tool downloads have at most three attempts with backoff;
package managers retry HTTP acquisition internally. Build, migration and test failures
are not retried automatically. The quality container runs in CI mode; Vitest and
Playwright gates reject focused tests and explicitly disable failure retries.
A `[resume]` line identifies a reused successful stage;
`[start]` and `[passed]`/`[failed]` show execution and elapsed time.

For the remaining phases, `run-state.json` records atomic checkpoints bound to the
sealed manifest, exact tools, OS/architecture, Docker engine/images, browser and
relevant environment settings.
Before skipping a stage, the runner verifies its output hashes and predecessor.
Missing or changed evidence reruns that stage and everything after it. Changed input
or environment rejects resume and requires a new candidate. Failed or interrupted
stages never count as passed. Concurrent runs in one checkout are refused.
Documentation is included in source identity too. Old runs without these checkpoints
cannot be imported as successful stages.
For source-only changes outside packaged files, unchanged package bytes can be sealed
into a new candidate, but its certification starts again. Changes to platform or
template package contents require repacking first. The template's README is packaged
content too. A checkpoint is never evidence for a later source revision.
For diagnosis before sealing, the individual `certify.mjs <profile>` commands accept
`artifacts` by default. Such unsealed results do not authorize publication.

## What certification covers

`verify-template.mjs` installs the packed template, checks substitutions, minimal
projects and all frontend entries/assets/classes. `verify-compose.mjs` creates the
app through the public `ngb.mjs create --packages` command and builds the
generated Dockerfiles and exercises failure ordering, private Keycloak discovery,
non-root hosts, health and browser login. The generated Dockerfiles are used unchanged;
local package acquisition is part of the public app tool. Upgrade profiles use the
public `ngb.mjs upgrade --apply` command against the frozen consumer copy.

`release.mjs certify` runs compatibility, all five external-consumer profiles,
performance-tooling contracts, the package-only MCP consumer and four Kit profiles.
`test-tooling.mjs` adds measured 100% coverage
for the explicit helper inventory plus negative process tests. A numeric result
for process launching is never manufactured.
The release runner uses `Dockerfile.quality` and a private source copy to run the
tooling checks on Linux through `full-quality.mjs --certification --preflight`.
Tooling and performance contracts have separate checkpoints, so a later failure
does not repeat earlier checks. Their candidate-bound aggregate is
`certification/quality-preflight.json`; its report identities are validated during
certification and `verify-candidate`. No platform coverage reports are required.
It never copies host `node_modules`, `bin`, `obj` or registry caches. The private Linux
workspace and its own caches are retained for the same candidate's retries. Its path
is in `certification-quality-workspace.json`. If unfinished checks must run again after
that workspace was deleted, it starts its stages from scratch.
Final evidence is written only after all profiles and required stages pass; neither
a partial checkpoint nor a cached package is sufficient to authorize publication.

The Compose gate builds the generated starter, not CRM or the other existing
vertical Dockerfiles. The separate local backend/frontend suites cover those verticals;
certification does not claim their complete regression coverage or Docker builds.
Run the separate [local container checks](../../packaging/PUBLISHING.md#check-local-containers-before-publication)
when changing those paths. Performance checks here cover diagnostic tooling and metric
contracts; volume regression tests remain in the local backend suite. Certification
does not run live k6 load profiles.

Upgrade profiles preserve every previously applied migration row, including its
checksum and installation metadata. They read the candidate platform assembly's
embedded migration inventory through Evolve and require the upgraded platform
history to match those names, versions and checksums. Successful new versioned
migrations may append to that history. The frozen application's own migration
history must remain identical. A second migrator run still requires exact equality
of the complete application snapshot, including all migration histories.

## Publication boundary

GitHub runs `platform-packages` to build NuGet/npm packages from the release commit.
`publish-platform-release` selects the successful main build and exact attempt,
waits for the existing `platform-release` environment approval, then publishes
those saved archives. PR builds cannot authorize publication. Manual dispatch
matches the dispatch commit and needs no operator-supplied run/artifact IDs.
Backend/Frontend suites, coverage, FULL Certification and AI Kit Certification
remain local prerequisites. GitHub does not receive local packages or reports.

The build manifest has scope `github-package-build` and binds the commit, Git tree,
repository, workflow run/attempt and complete package inventory. `build-release.mjs`
verifies these identities without claiming candidate certification. The local
`release.mjs seal/certify/verify-candidate` contract remains unchanged.

`publish.mjs --ci-build` and `verify-registry.mjs --ci-build` verify this build
manifest. Registry checks download published archives, compare NuGet canonical
payloads and signatures and npm integrity. They do not run a consumer application,
Docker, Playwright, Codex or Claude. Downloads share a 20-minute propagation budget;
retryable failures honor `Retry-After`. Identity/signature mismatches fail immediately.
Without `--ci-build`, these tools retain local candidate verification and the
registry-only clean-starter check.

Successful publication triggers `container-images`. It validates the CI publication
and promotion receipts with `build-release.mjs` before building the released commit.
Evidence is archived as `ngb-publication-evidence-attempt-<run_attempt>` and contains
only GitHub-produced packages and registry receipts. Failed attempts cannot authorize
images. Checkout, image tags and the infrastructure PR identify the released commit.
The NuGet/UI workflow names remain wrappers around the unified publisher.
See the [publishing runbook](../../packaging/PUBLISHING.md) for retry procedures.

## Diagnostics and cleanup

| Observation | Meaning / action |
| --- | --- |
| `EEXIST` for the template's `.env`, followed by `[passed] template` | Expected negative test: initialization must refuse to overwrite secrets. |
| `[failed]` or a nonzero final exit status | The run has not certified the candidate; inspect the failed stage and its diagnostics. |
| A nonzero Migrator exit in the intentional Compose failure scenario | Expected only if the enclosing Compose gate then passes; it verifies that hosts stay stopped. |
| Rollup ignores `/*#__PURE__*/` on two function declarations in SignalR | The bundler discards the misplaced comments. Retain the upstream diagnostics and check the production build. |
| `npm audit` vulnerabilities | Check the scope. High and critical findings in target graphs block certification. Historical diagnostics remain visible. |
| `Template package does not match current sources` | Repack the template before sealing; the error lists stale, missing or extra files. No candidate directory was created. |
| `Sources differ from the sealed candidate` | Use a new candidate for the changed source; do not edit old evidence. |
| `Certification inputs or environment changed` | The saved results cannot be reused for the changed tools, Docker images/resources or settings. |

Preserve the candidate directory and Linux workspace while investigating a failure.
Diagnostics may contain private configuration; do not upload complete workspaces.
The runner removes its disposable Compose services/volumes and Linux runner container
on normal completion. After abrupt termination, retrying that candidate also cleans
up its own labelled runner container and profile resources.

Unused `ngb-template-compose-*` images are rebuildable test application images.
`ngb-certification-quality:local` is the reusable quality environment. Removing it
does not delete source, database volumes or saved reports, but rebuilding costs time;
if the resulting image ID changes, existing checkpoints cannot be resumed. Avoid
deleting images or workspaces during an active run. Checkpoints are local and are
not transferred to GitHub.

## Audit findings that drive this release

- Existing packages already contained most reusable API, worker, migration and UI
  functions. External consumption did not require a new frontend architecture.
- There was no official independent application template or common five-profile
  upgrade certification pipeline. Existing vertical regression is retained.
- The frontend shared Tailwind configuration was repository-owned. The public
  preset now supplies that contract; the public Vite plugin also has a declaration.
- Container authentication needed private discovery with a separately validated
  public issuer. `MetadataAddress` is additive and keeps issuer validation intact.
- A fresh direct administrator route could run its guard before access loaded.
  The starter resolves access before mounting the router.
- Runtime baselines needed explicit first-publication versions for the three
  content packages. The content-only template is classified separately.
- Previous publication workflows rebuilt packages independently. The unified
  pipeline now publishes the selected GitHub build bytes and verifies registry identity.
  The maintainer completes certification locally before releasing.
- Check the starter's build dependencies as well as its runtime dependencies.
  See [Build dependency advisory](#build-dependency-advisory).

## Build dependency advisory

The [braces advisory](https://github.com/advisories/GHSA-vfj7-8cjw-p6xm)
was withdrawn on 2026-10-23. The starter uses `postcss-selector-parser` 6.1.6
and Vite 7.3.8, which include fixes for
[GHSA-rj75-hqrm-r3gf](https://github.com/advisories/GHSA-rj75-hqrm-r3gf) and
[GHSA-p4f5-76q4-ffq7](https://github.com/advisories/GHSA-p4f5-76q4-ffq7).
The UI workspace, standalone frontend, template and reference application
use the upstream `js-beautify` dependency graph. Keep the lockfiles aligned
with the version floors in the CLI dependency policy. Target installs use
`--strict-allow-scripts`. Review the package and its install script before
changing any version-specific `allowScripts` entry. The prebuilt macOS
`fsevents` module uses its packaged binary with the install script denied.

### Dependency Security

The release runner checks the repository's npm lockfiles and the target
lockfiles saved by all five external profiles. Each run refreshes the npm
audit, including development dependencies. Profile checkpoints bind the
manifest and lockfile to their build. The NuGet restore for each target
and API compatibility graph audits transitive packages. Historical graph
warnings remain in the compatibility report for investigation.

High and critical findings in a target graph, missing audit data and
unavailable advisory services block certification. Lower severities remain
visible in `certification/dependency-security.json`. The release evidence
binds this report to the package manifest. A failed audit invalidates the
previous success report, including when builds resume from checkpoints.

Run `npm audit --package-lock-only --include=dev` in the application's `web`
directory before publication. Existing applications have their own lockfiles.
Build only trusted repository content and configuration in isolated jobs with
resource limits.

## Maintaining the next release

Select supported exact source/target versions and update the matrix and per-package
baseline inventory. Freeze a new real source consumer from published packages;
record hashes and registry provenance before target changes. Preserve old fixtures.
Update candidate versions and the migration guide, run the complete matrix and
publish only the resulting immutable artifact set. A supported chain of adjacent
transitions does not certify an untested direct multi-minor jump.
