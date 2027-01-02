# External applications and upgrades

Use the official template to create an independent application, then update its
NuGet/npm dependencies through supported upgrade transitions. This page covers
application creation, extension boundaries and the upgrade contract.

New applications include the [AI Development Kit](../guides/ai-development-kit.md).
For an existing application, check `NgbPlatformVersion` in `Directory.Build.props`
and start with the [supported transition](#compatibility-and-supported-transitions)
for that release.

## Create an application

### From published packages

Install the .NET 10 SDK, a stable Node.js 26.x release, npm 11.20.0 or later,
and Docker with Compose v2. Check `node --version` and `npm --version` separately.
Some Node.js 26.x releases bundle an older npm. In that case, update npm for
the active Node.js installation and verify its version in the same shell.
The CLI checks Node.js before creation. Upgrade preview and apply check both tools
before reading the application. The current CLI reports both checks in
`node infrastructure/ngb.mjs doctor`.
Start Docker and run these commands in the directory that should contain your
new application. The install command selects the latest stable template from NuGet.

```sh
dotnet new install NGB.Platform.Templates
dotnet new ngb -n MyApplication
cd MyApplication
node infrastructure/configure.mjs administrator@example.com
node infrastructure/ngb.mjs start
```

Run `configure.mjs` once. It writes the administrator email and generated
credentials to a private, Git-ignored `.env` file and refuses to overwrite it.
On first startup, Compose runs the Migrator before starting the API and worker.
Check `docker compose ps -a` and `docker compose logs migrator` if startup stalls.
The Migrator must exit with code 0.

### Starter contents and first login

Open `http://localhost:5182` and sign in with the configured
email and `BOOTSTRAP_PASSWORD` from the application's `.env`. Under **Roles**,
create a role, edit its permissions, and inspect the changes in its audit history.

The starter includes the API, Migrator, Background Jobs, Watchdog, Vue frontend,
tests, assembly inspection helper, and AI Development Kit. The local Compose
deployment exposes the following services on the loopback interface.

| Service | Local address |
| --- | --- |
| Web application | `http://localhost:5182` |
| API health | `http://localhost:5181/health` |
| Background Jobs | `http://localhost:5184/hangfire` |
| Watchdog | `http://localhost:5185/health-ui` |
| Keycloak | `http://localhost:5180/admin/` |
| Seq | `http://localhost:5183` |
| pgAdmin | `http://localhost:5186` |
| PostgreSQL | `localhost:5187` |
| MinIO S3 API and console | `http://localhost:5188` and `http://localhost:5189` |
| Grafana | `http://127.0.0.1:5190` |
| OTLP HTTP/protobuf and gRPC from the host | `127.0.0.1:5191` and `127.0.0.1:5192` |

Run the registered `platform.schema.validate` job from the worker dashboard.
Watchdog monitors the application hosts and web client. The API, worker, and
Watchdog send logs to Seq and standard output. The starter also provisions
Grafana with a separate local administrator from its private `.env`. Application
export starts disabled. Follow the [receiver guide](../guides/observability.md#local-receiver)
to enable metrics, traces and the optional log copy in Loki.

Notes and Attachments are enabled by default for supported saved records.
PostgreSQL stores notes and attachment metadata. Compose initializes a private
MinIO bucket for file content. Set `FEATURE_NOTES=false` or
`FEATURE_ATTACHMENTS=false` in `.env` and redeploy to disable either feature.

From the application directory, `docker compose stop` stops the local services and
`docker compose start` resumes the existing containers with their saved data. To
rebuild and migrate an existing deployment, use the `deploy` procedure below.

The bootstrap identity has trusted Keycloak role `ngb-admin`. It works before a
platform user exists. Create/link its platform user by email and assign the
registered `application.administrator` role for user-specific Work Center behavior.
Active application administrators receive every registered permission, including
future permissions. Inactive accounts remain blocked, even with `ngb-admin`.
Changing a role's display name to Administrator grants nothing. Feature flags
remain independent of permissions.

Compose is a development deployment: loopback HTTP, Keycloak `start-dev`, private
PostgreSQL and non-root application containers. Production deployments must provide
TLS, production Keycloak, protected ingress/dashboard, managed secrets, restricted
DB accounts and tested backups. The browser runtime configuration is public.
`KeycloakSettings:MetadataAddress` optionally selects an internal discovery endpoint;
it does not change or disable JWT issuer validation.

## Grow only when needed

| Project | Responsibility | Allowed application references |
| --- | --- | --- |
| Definitions | Metadata, definitions, provider-neutral interfaces | None, or a dedicated abstractions library |
| Runtime | Validators, handlers, orchestration | Definitions/abstractions |
| PostgreSql | SQL, storage adapters, embedded migrations | Definitions/abstractions |
| API / Background Jobs | HTTP/worker composition | Definitions, Runtime, PostgreSql |
| Migrator | Discover and execute migration packs | PostgreSql migration assembly |

Runtime must not reference PostgreSql, Dapper, Npgsql or other concrete database
providers. PostgreSql must not reference Runtime. Domain layers must not import
hosting projects. Keep direct dependencies explicit. For an executable walkthrough,
see [Extend an external application](../guides/extend-external-application.md).

The template is for new applications. Installing a newer template never rewrites
an existing application. Upgrade existing applications through package, configuration
and source changes documented for the selected transition.

## Public frontend tooling

The public entry points include the root, `contracts`, `editor`, `layout`, `lazy`,
`navigation`, `work-center`, `styles`, `vite-public-assets` and `tailwind-preset`.
Use the packaged declarations and components; avoid private paths and monorepo aliases.
The preset extends the current Tailwind 3.4 architecture. PostCSS remains app-owned.
The generated Vite configuration installs the public asset plugin, and Tailwind
content includes application sources and `node_modules/@ngbplatform/ui/src`.

```js
import ngbPreset from '@ngbplatform/ui/tailwind-preset'

export default {
  presets: [ngbPreset],
  content: ['./index.html', './src/**/*.{vue,js,ts}', './node_modules/@ngbplatform/ui/src/**/*.{vue,js,ts}'],
}
```

The packed-package gate checks every entry point, declarations, assets, CSS tokens,
Vue props/emits/slots, peers, local PostCSS and production compilation outside the
workspace. Negative tests prove that incompatible changes fail the checker.

## Compatibility and supported transitions

Find your installed version in the sequence below and apply each step in order.
The migration sections give the tool and deployment instructions for each step.

**3.1.0 → 3.2.0 → 3.3.0 → 3.4.0 → 3.5.0 → 3.6.0 → 3.7.0**

Compatibility, certification and support are different promises:

- **Compatibility:** existing supported public APIs remain compatible within a
  major line. Every runtime NuGet package is compared against its first stable
  version in the major line and the selected previous release. npm contracts are
  compared with the published previous consumer.
- **Certified transition:** the exact source and target versions, app patch and
  persistent state pass the named runtime profiles.
- **Supported path:** the published migration guides identify the transitions
  users can follow. Adjacent certified steps do not imply a certified direct jump.

For a minor release, select the latest supported patch of the previous supported
minor and freeze its exact version. For a patch, select the previous supported
patch in that minor. Major upgrades require an explicit source range and migration
guide, including manual changes. No promise covers automatic compatibility of every
historical application.

The checked-in matrix selects **3.6.0 → 3.7.0**. Most runtime
packages have 3.0.0 as their major baseline. Attachments, Notes and Attachments.MinIO
were first published at 3.1.0. MCP and AI Assistant packages start at 3.3.0.
Existing runtime packages also use 3.6.0 as their previous release.
`NGB.Platform.OpenTelemetry` starts at 3.6.0.
`NGB.Platform.Communications` and `NGB.Platform.Communications.Smtp` start at 3.7.0.
`NGB.Platform.Templates` was first published at 3.2.0. Assembly compatibility
and symbols do not apply to that content package. The package-specific rules
are recorded in `packaging/nuget/baselines.json`.

## Install scripts

Review the application's `web/package.json` and the code its scripts invoke
before applying an upgrade. Preview runs no application hooks. The
`--ignore-scripts` flag on `npm exec` protects CLI acquisition. The upgrade also
uses it when populating the package cache and refreshing the lockfile.

During apply, the CLI runs `npm ci --strict-allow-scripts --workspaces=false`
in the temporary copy of `web`, then `npm run build`. This runs the application's
own lifecycle scripts, including `preinstall`, `install`, `postinstall` and
`prepare`. The staged build uses a temporary home and a restricted environment.
Keep hooks repeatable and avoid relying on developer credentials or external
side effects. File recovery cannot undo those effects.

For dependency install scripts, review each package, its source, locked version
and script. In `web/package.json`, use `allowScripts` to explicitly allow
(`true`) or deny (`false`) each reviewed dependency. Prefer exact package
versions for registry packages and the matching `file:` specifier for local
archives. The CLI preserves an existing policy, including an empty one. If npm
reports `ESTRICTALLOWSCRIPTS`, review the listed packages, record the decisions
and preview again. A missing decision, a failing hook or a script rewriting the
manifest or lockfile stops the upgrade before the CLI commits changes.

If hooks generate files, review the
[frontend output declaration](../guides/ai-development-kit-verification.md#generated-frontend-files)
in `ngb.config.json`. With declared outputs, apply repeats the frontend install
and build in a separate copy without those files. Missing or different results
stop the update. The report records the comparison under `execution.generated`.
Review scripts for side effects before applying because they run twice.

The CLI discards the temporary build directory. Run
`npm ci --strict-allow-scripts --workspaces=false` in `web` after upgrading to
refresh local dependencies and regenerate any files produced during installation.
For custom Docker builds, copy the files used by install hooks before `npm ci`.

## Migrate 3.6.0 to 3.7.0

Check for stable Node.js 26.x and npm 11.20.0 or later before upgrading.
From the root of the 3.6.0 application, preview the upgrade with the 3.7.0 CLI.

```sh
npm exec --ignore-scripts --package=@ngbplatform/cli@3.7.0 -- ngb upgrade --app . --to 3.7.0
```

Review the dependency actions in the preview. The CLI changes the previous
template's `engines.node` to `>=26 <27` and adds `engines.npm` with `>=11.20.0`
when absent. It preserves custom constraints. If one excludes your active tools, review it and
preview again. The generated Docker build stays pinned to Node.js 26.13.1.

The CLI checks the application's own lockfile, including nested packages. It removes
the old template override for `js-beautify` only when it still matches the
published template. The plan can approve the build script for an exact
`esbuild` package when the version, registry URL and integrity match the
reviewed package. The prebuilt `fsevents` module needs no installation script,
so the matching package receives an explicit denial. Existing `allowScripts`
settings take precedence. Review [install scripts](#install-scripts) before applying.

The CLI updates unchanged Dockerfiles for Node.js and the
GSSAPI runtime. A customized image that needs either change requires manual
review. Applications without these Dockerfiles keep their deployment layout.

Use `--format json` to obtain `plan.planSha256`. Repeat the command with
`--apply --plan-sha256 <reviewed-hash>` to reject changes since preview.
Resolve incompatible pins or custom sources in the application and preview
again. The CLI resolves affected packages in a temporary copy, checks the
resulting lockfiles and builds the application before committing the changes.
Review the diff and run `npm audit --package-lock-only --include=dev` in
`web` before deployment.

Preserve application source, custom gateway implementations, private
configuration and Kit customizations. Stop the old API and Jobs before running
the 3.7.0 Migrator. The new tables start empty and In-App preferences retain
their original channel value.
Upgrade API and Jobs together. Enable external delivery separately using the
[Communications guide](/guides/communications#configure-and-deploy).

## Migrate 3.5.0 to 3.6.0

Run the target CLI from the existing application root.
Preview the plan, preserve local changes and resolve conflicts before applying it.

In projects that reference `NGB.Platform.PostgreSql` directly, the CLI updates
the direct Dapper reference from `2.1.89` to `2.1.100`, the minimum required by
the new provider. If you manage Dapper centrally, through a property or with a
different version constraint, check that it permits `2.1.100` or later before
applying the upgrade. An older direct version can cause NuGet error `NU1605`.

```sh
npm exec --ignore-scripts --package=@ngbplatform/cli@3.6.0 -- ngb upgrade --app . --to 3.6.0
npm exec --ignore-scripts --package=@ngbplatform/cli@3.6.0 -- ngb upgrade --app . --to 3.6.0 --apply
```

Keep application-owned Compose, host startup and private environment settings.
The SDK, UI, CLI and Kit update keeps telemetry opt-in. The optional
`NGB.Platform.OpenTelemetry` package starts with this release. Follow
[Getting Started with Observability](../guides/observability.md) to enable it.

Take and verify a backup, stop all old writers and run Migrator before starting
the new hosts. The nullable `trace_parent` column is required even when export
is disabled. Existing pending events remain valid. A conflicting column stops
migration. Resolve the conflict before starting new writers. Do not use repair
to bypass it. Rehearse recovery on a copy, including starting the old binaries
against the additive schema. Preserve queued events and migration history.

## Migrate 3.4.0 to 3.5.0

For this earlier step, use the 3.5.0 CLI. Review conflicts with locally edited Kit
files before applying the coordinated SDK, UI, CLI and Kit update.

```sh
npm exec --ignore-scripts --package=@ngbplatform/cli@3.5.0 -- ngb upgrade --app . --to 3.5.0
npm exec --ignore-scripts --package=@ngbplatform/cli@3.5.0 -- ngb upgrade --app . --to 3.5.0 --apply
```

Run the application's acceptance tests and follow the deployment procedure below.

Existing document and report types can continue to use standard output. To add an
XLSX layout, register a template in the module that owns the type. For users who
need **Where used**, review the target type's **View Where Used** permission and
read access to the referring objects. Active administrators receive the capability
automatically. See [Output templates and Where used](../guides/output-templates-and-where-used.md).

## Migrate 3.3.0 to 3.4.0

Use the exact CLI for this transition. From the application directory, preview
the plan, review it, then repeat the command with `--apply`.

```sh
npm exec --ignore-scripts --package=@ngbplatform/cli@3.4.0 -- ngb upgrade --app . --to 3.4.0
```

The upgrade validates isolated builds before committing a recoverable transaction.
It does not run migrations, start services or introduce the new starter's tests
into an existing business application. Integrate application-owned `ngb.config.json`
and test projects explicitly. Run business acceptance and the deployment/backup
procedure below against the matching target. Verify that persisted data,
permissions, history and jobs survive the upgrade.

### Reference-register storage update

3.4.0 includes platform migration
`V2026_11_09_0100__reference_register_recorder_cancellation.sql`. It discovers
periodic `SubordinateToRecorder` registers from the application's own metadata,
including registers unknown to the platform authors, and adds internal column
`__is_recorder_cancellation boolean NOT NULL DEFAULT false` to existing records
tables. Newly created tables receive it through the standard schema service.
Independent and nonperiodic registers do not require this column.

Updating NuGet packages or running the SDK/Kit upgrade command does **not** execute
SQL. Use this deployment sequence:

1. Update and build matching packages for the API, workers and Migrator. Take and
   verify the consistent backup described in the deployment procedure.
2. Stop all old API/worker writers and schedule the migration in a maintenance
   window: adding the column and its constraint acquires table locks.
3. Run the **updated** Migrator against the existing application database. Its
   platform pack applies the migration automatically; application developers do
   not write a separate migration for each register.
4. If migration fails, keep the target hosts stopped. A conflicting business or
   unowned column is reported rather than silently overwritten; inspect it and
   resolve the conflict before retrying.
5. After successful migration, start all matching target hosts and check schema
   health and application acceptance. Do not mix old and new RR readers/writers.

The standard SDK's handler signatures, write/read DTOs and business `Values`
remain unchanged. Custom SQL depending on the complete physical row shape (for
example copying `SELECT *` into an old archive table) needs review. Custom readers
and providers must implement the corresponding cancellation semantics; recompiling
an old reader alone does not fix its selection algorithm.

The migration preserves every previous field value and treats old rows as
unmarked. It cannot safely infer whether an old deletion represented intentional
business deletion or automatic cancellation. Previously incorrect current states
are not automatically repaired. Investigate a confirmed affected document and use
an authorized lifecycle correction, respecting closed-period restrictions; do not
bulk-relabel or delete historical records. Trade's price-reader fixes require no
Trade-specific schema migration.

## Migrate 3.2.0 to 3.3.0

Use the application tool bundled with the 3.3.0 NuGet template for this transition.

The automated tool expects one root `.sln`/`.slnx`, a root `Directory.Build.props` with one unconditional
`NgbPlatformVersion`, `NuGet.Config` with explicit sources and source mapping, and
`web/package.json` with an exact `@ngbplatform/ui` dependency. Backend and frontend
must both start at 3.2.0. Explicit and centrally managed NGB package versions are
supported within that layout. Other layouts, conditional versions and custom
version expressions require a reviewed manual migration; the tool refuses them.

From the directory containing your existing `MyApplication`, install the 3.3.0
template from NuGet and generate the matching tool in a separate directory.
Use it to preview the update, then apply the reviewed plan.

```sh
dotnet new install NGB.Platform.Templates@3.3.0
dotnet new ngb -n UpgradeTool -o UpgradeTool
node UpgradeTool/infrastructure/ngb.mjs upgrade --app MyApplication --to 3.3.0
node UpgradeTool/infrastructure/ngb.mjs upgrade --app MyApplication --to 3.3.0 --apply
```

Preview is read-only. Apply validates both builds in an isolated copy before
updating dependency files and lockfiles. The tool preserves application source,
runtime configuration and secrets. It saves the original files under
`.ngb/upgrades`. Concurrent edits, inconsistent
versions and unsupported transitions are rejected. Build validation does not run
the application's business tests. Applying does not stop services or run migrations.

1. Back up PostgreSQL, Keycloak state and optional object storage consistently.
   Test restore before the maintenance window. Record the current app/configuration
   and package versions. Stop API and worker writers before target migration.
2. Review the command's changes: `NgbPlatformVersion`, direct NGB dependencies
   and `@ngbplatform/ui` must resolve to exact `3.3.0`. Commit the dependency files
   and regenerated lockfiles. Preserve application code, data and storage volumes.
3. Keep existing application configuration and source. For an
   API container using a public localhost issuer during development, configure the
   internal `MetadataAddress`; production still requires a valid trusted issuer.
   MCP remains opt-in: dependency upgrades alone do not add MCP host composition
   or enable the endpoint. Follow the MCP opt-in steps below when it is needed.
4. Build the matching hosts/frontend and run the target Migrator once. Keep API
   and workers stopped if it fails. Resolve the reported issue and follow the
   migration's documented retry procedure. Repeating successful migrations must
   preserve checksums/history and must not duplicate seed data or effects.
5. Start the target API, worker and frontend. Verify health, login, role/audit flows,
   pending jobs and the application's own business scenarios before reopening traffic.

After reviewing the dependency diff, testing the app and taking a consistent backup,
deploy the generated Compose topology with:

```sh
node infrastructure/ngb.mjs deploy --backup-confirmed
```

For an app without the bundled tool but with the compatible Compose topology, use
`node /path/to/NGB/ngb.mjs deploy --app /path/to/MyApplication --backup-confirmed`.
This requires buildable services named `api`, `jobs`, `web` and `migrator`, with API
and jobs depending on successful migration. PostgreSQL and Keycloak must already be
running; `deploy` does not start dependencies. The command builds images, stops
writers, runs Migrator and starts hosts only after successful migration. Custom
Compose/Kubernetes topologies retain their deployment procedure. An ordinary
`start` refuses existing containers; use `docker compose start` to resume them.
During `deploy`, Migrator output is streamed to the terminal from a temporary
container that is removed afterwards. The `migrator` service's old logs are not
evidence of this deployment; retain the deploy output and check current API/worker
health before reopening traffic.

New apps generated at 3.3.0 are already on the target; the 3.2.0 → 3.3.0 upgrade
command is not a refresh command for those apps. A future target requires a
registered transition and, where specified, a newer CLI. Template installation or
dependency upgrade does not replace an existing app's bundled tool or source files.

Do not use `down --volumes` against application data. Downgrading binaries does not
undo database migration. Recovery restores the complete consistent backup set unless
the transition publishes and validates a more specific recovery path. Mixed-version
workers, rolling deployments and zero-downtime upgrades are outside this upgrade contract.

### Opt in to MCP after upgrading

An existing application must reference `NGB.Platform.Mcp.AspNetCore` at the same
exact 3.3.0 version as its other platform packages. Add `AddNgbMcp(configuration)`
to the API's service registration and `MapNgbMcp()` to its endpoint mapping, using
the existing authentication and authorization middleware. Set the common
`Ngb:Hosting:PublicApiUrl` and explicitly enable `FeatureManagement:Mcp` in the API
environment. New 3.3.0 templates already contain this composition and default the
feature to disabled.

MCP executes authorized reads as the existing user through the API's bearer
authentication scheme. See the [MCP guide](/guides/mcp-server) for host composition,
user access tokens, HTTPS, local-development settings and supported read tools.
The upgrade tool preserves user source and configuration; apply this opt-in
explicitly rather than expecting a dependency update to rewrite them.

## Migrate 3.1.0 to 3.2.0

This historical transition remains registered in the application tool. Use the
[3.2.0 release guide](https://github.com/ngbplatform/NGB/blob/v3.2.0/docs/architecture/external-app-upgrades.md)
and the corresponding published packages and evidence. Apps starting at 3.1.0
must complete that step before following the 3.2.0 → 3.3.0 instructions above.
Historical source fixtures and certification results are not relabelled as 3.3.0.

## Certification scope and evidence

Five mandatory profiles run outside the repository, using exact packed artifacts,
fresh application/package extraction directories, explicit package sources and no
workspace/source fallback. Profiles using the same package set can share download
caches. The clean-starter profile and registry smoke use fresh download caches.

| Profile | Evidence |
| --- | --- |
| clean-starter | Installed template, real login/role lifecycle/audit, admin contract, worker job, health/logs, migration sequencing; no MinIO |
| generated-extension | Fresh generated app plus custom catalog, Runtime validator/handler, PostgreSQL provider and app migration |
| core-upgrade | Frozen published 3.6.0 app upgraded to 3.7.0, maintenance stop, target migration on the same state, preserved data/grants/audit/history, continued custom behavior and queued-job idempotence |
| notes-upgrade | Existing and new Notes, history and authorization; Attachments disabled and no MinIO |
| attachments-upgrade | Existing/new attachment metadata and objects, matching download SHA-256, authorization and private MinIO |

The source fixture's files and registry provenance are immutable. Changes applied during
the upgrade are recorded separately. Infrastructure container/volume identities remain constant
across each upgrade. The original UI flow runs before the version change; recreating
target state is not an upgrade test.

The fixture migration `V2026_10_06_0100__certification_checkpoint.sql` belongs to
the certification app, not to the default starter or platform migration pack.
During upgrade certification its Migrator applies it to the disposable
`certification` database on local port 5183 before creating source-version data.
The same database is then reused for the target-version migration and preservation
checks. The generated-extension profile installs the example's DDL separately.
Normal template creation does not create either checkpoint table. Following the
extension tutorial intentionally adds them to that application's own database.

The current matrix retains `mcp-external`, an independent package-only consumer
with real Keycloak. MCP platform contract and vertical API host tests belong to
the maintainer's manual Backend regression. Historical 3.3.0 evidence retains
its original three MCP gates.
Upgrade profiles verify explicit MCP opt-in on the preserved application state;
their assertions do not turn every existing business feature into a certified
external upgrade scenario.

Documents, relationships, accounting, operational/reference registers, reporting and
projections retain their broader regression suites. The maintainer runs
platform and application Backend/Frontend tests and full coverage independently.
FULL Certification neither invokes these suites nor requires their reports.
The Compose check builds the generated starter. Sample application images
have a separate container-build check after package publication.

`quality/external-consumer/matrix.json` lists the checks for local packages
and published registry packages. `quality-inventory.json` classifies executable
helpers, generated code, static content and orchestration. Four Kit profiles
verify artifacts, contracts, the independent application and coordinated
upgrades. AI Kit Certification verifies agent results against the exact
package set under test.

Manual backend and frontend coverage thresholds remain 100%. Certification
checks its tooling, performance and consumer reports separately. Orchestration
tests exercise real execution and failure paths.

## Certified package identity

Certification records exact NuGet/npm package identities, the frozen source
fixture and the upgrade matrix. Registry verification checks published NuGet
signatures and canonical payloads and npm integrity. The optional local registry
certification also starts a clean consumer restoring only from registries.

The maintainer runs FULL Certification, AI Kit Certification, Backend/Frontend tests and full coverage
locally before release. GitHub builds NuGet/npm packages from the release commit,
publishes that build's archives and verifies their registry identities. It does not
repeat certification or import local packages/reports. Its build manifest records
CI provenance, not proof that the separately built local archives have identical bytes.
