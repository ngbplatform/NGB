<p align="center">
  <a href="https://ngbplatform.com">
    <img src="ui/ngb-ui-framework/src/assets/ngb_logo_color.svg" alt="NGB Platform" width="220" />
  </a>
</p>

<h1 align="center">NGB Platform</h1>

<p align="center">
  <strong>Open-source .NET + PostgreSQL platform for document-driven business applications.</strong>
</p>

<p align="center">
  Define business documents in .NET and use the shared Vue UI to enter, post, and trace them through registers and reports.
</p>

<p align="center">
  <a href="https://www.nuget.org/profiles/ngb_platform">
    <img src="https://img.shields.io/badge/nuget-NGB.Platform.*-004880?logo=nuget" alt="NGB Platform NuGet packages" />
  </a>
  <a href="https://www.npmjs.com/package/@ngbplatform/ui">
    <img src="https://img.shields.io/npm/v/@ngbplatform/ui?label=npm%20%40ngbplatform%2Fui&logo=npm" alt="@ngbplatform/ui npm package" />
  </a>
</p>

<p align="center">
  <a href="https://ngbplatform.com">Website</a>
  ·
  <a href="https://docs.ngbplatform.com">Docs</a>
  ·
  <a href="#live-demos">Live demos</a>
</p>

---

NGB provides a reusable foundation for building business applications across
industries. Developers define business documents, workflows, and domain-specific
rules, while the platform handles data persistence, transaction processing,
audit history, reporting, security, and user interfaces.

<details>
<summary>Table of contents</summary>

- [Build your first application with AI](#build-your-first-application-with-ai)
- [Live demos](#live-demos)
- [Core capabilities](#core-capabilities)
- [Architecture](#architecture)
- [Technology stack](#technology-stack)
- [Getting started](#getting-started)
- [Testing and quality](#testing-and-quality)
- [Documentation](#documentation)
- [Contributing](#contributing)
- [License](#license)

</details>

## Build your first application with AI

The **AI Development Kit** ships with the NGB application template. It gives
Codex and Claude Code project instructions, skills, SDK references, and working
examples for the installed platform version. The generated application uses
published NuGet and npm packages, so you can start without cloning NGB.

### Quick start

Install the .NET 10 SDK, a stable Node.js 26.x release, npm 11.20.0 or later,
and Docker with Compose v2.
Start Docker, then run these commands in the directory where you keep your projects.

```sh
dotnet new install NGB.Platform.Templates
dotnet new ngb -n FieldService
cd FieldService
node infrastructure/configure.mjs administrator@example.com
node infrastructure/ngb.mjs start
```

Open [http://localhost:5182](http://localhost:5182) and sign in with
`administrator@example.com` and the `BOOTSTRAP_PASSWORD` from `FieldService/.env`.
You can create a role under **Roles** and inspect its audit history.

Open the `FieldService` folder in Codex or Claude Code. Describe the first
workflow you want to add, who can perform it, and how to verify the result.
The [AI Development Kit guide](docs/guides/ai-development-kit.md) walks through
an equipment inspection from the initial request to browser verification.

### Video demonstration

Watch how a business requirements document becomes a working tool rental
application with rental agreements, returns, payments, and reports.

[![From Business Requirements to a Real App — NGB AI Development Kit](https://img.youtube.com/vi/fEMJHnQRSz8/maxresdefault.jpg)](https://youtu.be/fEMJHnQRSz8)

[Watch the full demonstration on YouTube](https://youtu.be/fEMJHnQRSz8) ·
[Explore the Tool Rental Management source code](https://github.com/ngbplatform/ToolRentalManagement)

## Live demos

Sign in to any of the four demos as Alex Carter, the demo administrator.
Use `alex.carter@demo.ngbplatform.com` and the password `DemoAdmin!2026`.

| Application | What to explore |
| --- | --- |
| [Trade](https://trade-demo.ngbplatform.com) | Open a sales invoice, inspect inventory movements, and run **Inventory Balances**. |
| [Property Management](https://pm-demo.ngbplatform.com) | Follow a lease through rent charges and payments, or trace a maintenance request to a work order. |
| [Agency Billing](https://ab-demo.ngbplatform.com) | Compare a client contract, recorded hours, and the resulting sales invoice. |
| [CRM](https://crm-demo.ngbplatform.com) | Follow a lead through qualification and conversion, then review opportunities and quotes. |

## Core capabilities

| Capability | What you can do |
| --- | --- |
| [Application SDK](docs/guides/extend-external-application.md) | Build your own modules with NuGet and npm packages. Use the [AI Development Kit](docs/guides/ai-development-kit.md) for examples and verification. |
| [Catalogs and documents](docs/architecture/definitions-and-metadata.md) | Define fields, line items, and lookups in .NET. The shared Vue UI uses that metadata to render lists and editors. |
| [Document actions](docs/architecture/document-actions.md) | Set separate rules for saving drafts and posting documents. [Reverse entries](docs/architecture/append-only-and-storno.md) without losing the originals. |
| [Accounting](docs/architecture/accounting-effects.md) and registers | Trace ledger entries to their source. Use [operational registers](docs/architecture/operational-registers.md) for balances and [reference registers](docs/architecture/reference-registers.md) for values effective on a given date. |
| [Reports](docs/architecture/reporting.md) and [output templates](docs/guides/output-templates-and-where-used.md) | Filter, group, and drill into results. Design XLSX layouts for document printing and report downloads. |
| [Document Flow](docs/architecture/document-flow.md) and [Reference Explorer](docs/guides/output-templates-and-where-used.md#find-direct-references) | Follow a transaction across documents or find records that refer directly to a selected item. |
| [Attachments and Notes](docs/architecture/attachments-and-notes.md) | Keep files and comments with a record and control access through record and content permissions. |
| [Work Center](docs/architecture/work-center.md) | Assign tasks to users or roles and deliver in-app notifications when business events occur. |
| [Communications](docs/guides/communications.md) | Preview and queue messages, track delivery, and resend from history. Use the built-in SMTP adapter or [add a channel](docs/guides/communications.md#add-a-channel). |
| [Security](docs/platform/security-and-permissions.md) and [Audit Log](docs/platform/audit-log.md) | Sign in with Keycloak, control access by role, and see who changed a record and when. |
| [Background jobs](docs/platform/background-jobs.md) and [observability](docs/guides/observability.md) | Schedule work, check service health with [Watchdog](docs/platform/watchdog.md), and correlate metrics, traces, and logs. |
| [MCP Server](docs/guides/mcp-server.md) and [AI Assistant](docs/guides/ai-assistant.md) | Give AI clients and the in-app assistant read-only access to records and reports within the user's permissions. |

Use [feature flags](docs/architecture/feature-flags.md) to enable optional
features for a deployment. Roles determine who can use them.

## Architecture

Your application defines what happens when a user posts a document. For
example, your posting handler determines which accounts to debit and credit.
NGB commits the ledger entries and the document's new status in the same
database transaction.

- **Application modules** define catalogs, documents, validation rules, and
  posting handlers. You register these modules in the [hosts](docs/start-here/host-composition.md)
  that run them.
- **Web UI and API** share record metadata. The Vue UI displays available
  actions, and the ASP.NET Core API enforces permissions.
- **Runtime** services in `NGB.Runtime` coordinate validation, run posting
  handlers, and record the outcome in the audit log.
- **Persistence** interfaces in `NGB.Persistence` define how the runtime reads
  and writes data. `NGB.PostgreSql` implements them for PostgreSQL.
- **Operational hosts** run independently of the API. Migrator applies schema
  changes, the Jobs host runs scheduled work and delivers queued messages,
  and Watchdog monitors service health.

See [Layering and dependencies](docs/architecture/layering-and-dependencies.md)
for the project boundaries or [Runtime request flow](docs/architecture/runtime-request-flow.md#architecture-flow)
to follow a document action or report request.

<details>
<summary>Repository structure</summary>

| Location | Contents |
| --- | --- |
| [NGB.sln](NGB.sln) | Platform libraries, demo applications, hosts, and backend tests |
| [ui/](ui/) | Shared Vue components, four web applications, and the Keycloak theme |
| [ai-devkit/](ai-devkit/) | Kit instructions, skills, examples, and public SDK references |
| [packaging/](packaging/) | NuGet packages, application template, and publishing instructions |
| [quality/](quality/) | Integration fixtures, coverage checks, and release verification |
| [quality/ai-devkit/](quality/ai-devkit/) | Kit contract checks and real-agent evaluations |
| [performance-tests/](performance-tests/) | Grafana k6 workloads and analysis tools |
| [docs/](docs/) | VitePress documentation and developer guides |

The demo applications illustrate two ways to integrate NGB. Property Management,
Trade, and Agency Billing reference platform projects directly. CRM consumes
NuGet packages and builds its standalone web image with the published
`@ngbplatform/ui` package. See the [repository map](docs/start-here/repository-structure.md)
for the projects and their responsibilities.

</details>

## Technology stack

| Area | Technologies |
| --- | --- |
| API and business logic | .NET 10, ASP.NET Core, C# |
| Data and migrations | PostgreSQL, Npgsql, Dapper, Evolve |
| Web client | Vue 3, TypeScript, Vite, Tailwind CSS |
| Identity and file storage | Keycloak, MinIO |
| Background jobs, logs, and health | Hangfire, Serilog, Seq, Watchdog |
| Observability and diagnostics | OpenTelemetry, Grafana, Prometheus, Tempo, Loki |
| AI integration | MCP C# SDK, Microsoft.Extensions.AI |
| Local environments | Docker Compose |

## Getting started

### Create an application

Use the [quick start](#quick-start) to run an independent application from the
latest stable template. You can also [add a catalog and a validation rule](docs/guides/extend-external-application.md)
directly in .NET. See [application setup and first login](docs/architecture/external-app-upgrades.md#create-an-application)
for service addresses and startup checks.

### Upgrade an existing application

Check the application's `NgbPlatformVersion` in `Directory.Build.props`. Find
that release in the [supported upgrade paths](docs/architecture/external-app-upgrades.md#compatibility-and-supported-transitions)
and follow each step in order. Use the commands and deployment instructions
for the transition you are applying.

Preview the upgrade from the application root and resolve any local Kit
conflicts before applying the plan. Test the updated application before deployment.

### Develop the platform locally

Use this checkout to work on the platform or its four demo applications.
Install the .NET 10 SDK, Node.js 26.x, npm 11.20.0 or later, Docker Compose v2
with Linux containers, and Bash. Check `node --version` and `npm --version`
separately. Some Node.js 26.x releases include an older npm. On Windows, use
WSL2 for the shell scripts.
Platform certification, performance tests, CI and Docker builds use Node.js 26.13.1
for reproducibility.

```sh
git clone https://github.com/ngbplatform/NGB.git
cd NGB
```

<details>
<summary>Run a demo with Docker Compose</summary>

[Trust and export the HTTPS certificate](docs/start-here/run-locally.md#https-certificates)
to `$HOME/.aspnet/https/servercert.pfx`. Use the `ASPNET_CERT_PASS` value from
the selected demo's `.env.*` file. Then run one of the following from the
repository root.

| Demo | Start command | Web address |
| --- | --- | --- |
| Property Management | `docker compose -f docker-compose.pm.yml --env-file .env.pm up --build` | http://localhost:5173 |
| Trade | `docker compose -f docker-compose.trade.yml --env-file .env.trade up --build` | http://localhost:5174 |
| Agency Billing | `docker compose -f docker-compose.ab.yml --env-file .env.ab up --build` | http://localhost:5175 |
| CRM | [Build with registry packages and start CRM](docs/start-here/run-locally.md#start-crm) | http://localhost:5176 |

See [Run locally](docs/start-here/run-locally.md) for service endpoints, Windows
setup, and instructions for running individual hosts in an IDE.

</details>

For a released version, restore the solution from NuGet.org and build it.

```sh
dotnet restore NGB.sln --configfile NuGet.Registry.Config
dotnet build NGB.sln --no-restore
```

CRM requires the platform packages matching the checkout. For a branch ahead
of the published packages, [prepare local artifacts](packaging/PUBLISHING.md#prepare-local-artifacts)
and use `dotnet restore NGB.sln` with the repository's `NuGet.config` before building.

## Testing and quality

Run backend tests from the repository root after the build. Docker must be
running for the [integration tests](quality/integration/README.md).

```sh
dotnet test NGB.sln --no-restore
```

The frontend suite checks types, public API compatibility, unit tests, browser
components, and end-to-end workflows. The [content tests](docs/architecture/attachments-and-notes.md#validation)
also use .NET and Docker.

```sh
cd ui
npm ci --strict-allow-scripts
npx playwright install
npm run test:all
cd ..
```

<details>
<summary>Coverage, performance, and certification</summary>

Run the coverage scripts from the repository root. Both enforce 100% coverage
thresholds. Each writes `coverage-summary.json` and `report/index.html` under
`artifacts/coverage/backend-full/` or `artifacts/coverage/frontend-full/`.

```sh
./run-backend-full-coverage.sh
./run-frontend-full-coverage.sh
```

Set `NGB_BACKEND_COVERAGE_JOBS` and `NGB_FRONTEND_COVERAGE_JOBS` to control
concurrency. The defaults are 2 and 1 respectively.

- [run-full-quality.sh](run-full-quality.sh) combines both coverage runs with
  cross-browser and tooling checks. See the [prerequisites](packaging/PUBLISHING.md#when-to-run-full-quality-locally).
- [Performance testing](performance-tests/README.md) includes k6 workloads for
  Property Management and smoke tests for Trade and Agency Billing. The isolated
  [Communications profiles](performance-tests/docs/performance/communications.md)
  measure history queries, delivery, and upgrades. Load, stress, and soak tests
  also exercise concurrent CRM writes. The [observability benchmark](performance-tests/docs/performance/diagnostics.md#observability-overhead)
  measures the cost of collecting telemetry.
- [FULL Certification](quality/external-consumer/README.md)
  checks the release packages against independent applications and upgrades.
- [AI Kit Certification](quality/external-consumer/README.md#ai-kit-certification)
  runs the development scenarios with Claude Code and Codex.

</details>

## Documentation

- [Documentation home](https://docs.ngbplatform.com) and [platform introduction video](https://youtu.be/jeZZZaD8OoM)
- [Create an application](docs/architecture/external-app-upgrades.md#create-an-application) and [verify it with the CLI](docs/guides/ai-development-kit-verification.md)
- [Developer workflows](docs/guides/developer-workflows.md) and [platform extension points](docs/guides/platform-extension-points.md)
- [Public API reference](docs/reference/platform-api-surface.md) and [platform projects](docs/reference/platform-projects.md)
- [Configure Communications](docs/guides/communications.md#configure-and-deploy) and [trace a request](docs/guides/observability.md#follow-a-request)
- [Changelog](CHANGELOG.md) and [release instructions](packaging/PUBLISHING.md)

## Contributing

See the [contribution guide](CONTRIBUTING.md) for the development workflow
and how to propose changes. Report security issues through the
[security policy](SECURITY.md).

## License

NGB Platform is licensed under the [Apache License 2.0](LICENSE).
