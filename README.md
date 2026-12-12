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

NGB helps .NET teams build business applications such as inventory systems,
billing tools, and industry-specific software. For example, posting a sales
invoice in Trade reduces stock at the selected warehouse. You can see the
change in **Inventory Balances**, inspect the invoice's movements, and print
the invoice from the same application.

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

Install the .NET 10 SDK, Node.js 24.19.x with npm, and Docker with Compose v2.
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

### Business documents and catalogs

Define catalogs, document fields, line items, and actions in .NET. The shared UI
uses the metadata to render lists, editors, and lookups. Application code
supplies validation and posting rules. For example, a draft can be incomplete
while posting requires a valid customer and invoice lines.

[Document actions](docs/architecture/document-actions.md) control which operations
are available on each record. The [Work Center](docs/architecture/work-center.md)
collects tasks and notifications for the signed-in user and their roles.

### Accounting and registers

| Business question | NGB capability |
| --- | --- |
| How many units were in each warehouse at month-end? | [Operational registers](docs/architecture/operational-registers.md) calculate balances and turnovers from movements. |
| Which price applied on the invoice date? | [Reference registers](docs/architecture/reference-registers.md) resolve values effective at a point in time. |
| Which entries did this document produce? | [Accounting](docs/architecture/accounting-effects.md) links ledger entries to their source documents when the application uses financial posting. |

### Reporting and output templates

Users can filter, group, and drill into [reports](docs/architecture/reporting.md).
A module can register an XLSX workbook to format a document's **Print** preview
or a report's **Download**. Report exports follow the user's selected columns
and grouping. Types without a template use the standard layout.

Trade includes [five document templates and three report templates](docs/guides/output-templates-and-where-used.md#included-trade-workbooks).
The [Output Templates guide](docs/guides/output-templates-and-where-used.md)
shows how to define repeating rows, totals, and formatting in Excel.

### Document Flow and Reference Explorer

Use [Document Flow](docs/architecture/document-flow.md) to follow the chain of
documents behind a transaction, such as a charge, payment, and settlement.

Use **More actions → Related views → Where used** to find records that directly
reference a saved catalog item, document, or general journal entry. For example,
open a warehouse to see which transfers refer to it. Search and group totals
include only records the user can read. [Reference Explorer](docs/guides/output-templates-and-where-used.md#find-direct-references)
has its own `view_where_used` permission.

### Attachments and Notes

[Attachments and Notes](docs/architecture/attachments-and-notes.md) let users
add files and comments to saved records. Access follows the parent record.
PostgreSQL stores notes and file metadata, and the MinIO adapter stores file
contents in a private bucket. The parent audit history records changes.

### Security and permissions

Keycloak provides sign-in. NGB roles control what users can see and do.
The API enforces permissions, and the UI uses them to show available menus,
actions, and reports. Active administrators receive all registered permissions.
[Security and permissions](docs/platform/security-and-permissions.md) explains
role assignment, administrator access, and feature flags.

### MCP Server and AI Assistant

The optional [MCP Server](docs/guides/mcp-server.md) exposes read-only tools
through the application API. Clients can inspect metadata, records, reports,
document effects, and audit history. The `ngb_where_used` tool returns the same
visible references as the UI for the current user.

The [AI Assistant](docs/guides/ai-assistant.md) uses those tools inside the web
application. It requires both MCP and the assistant feature to be enabled.
The API host selects the model provider and holds its credentials. Available
adapters include Ollama, OpenAI-compatible Chat Completions, Anthropic, and
Amazon Bedrock.

## Architecture

The Trade API host combines the shared platform with Trade's business rules
and storage adapters. `NGB.Runtime` coordinates validation and posting. It
accesses storage through interfaces defined in `NGB.Persistence` and
implemented by `NGB.PostgreSql`.

Each arrow below points from a project to a direct dependency. The diagram
shows selected references from the Trade API.

```mermaid
flowchart TB
    Host["NGB.Trade.Api"] --> Api["NGB.Api"]
    Host --> Rules["NGB.Trade.Runtime"]
    Host --> Storage["NGB.Trade.PostgreSql"]
    Api --> Runtime["NGB.Runtime"]
    Rules --> Runtime
    Storage --> Provider["NGB.PostgreSql"]
    Runtime --> Persistence["NGB.Persistence"]
    Provider --> Persistence
```

See [Layering and dependencies](docs/architecture/layering-and-dependencies.md)
for the full context and [Runtime request flow](docs/architecture/runtime-request-flow.md#architecture-flow)
to follow a document action and a report request through the system.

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

Property Management, Trade, and Agency Billing reference platform projects
directly. CRM consumes versioned NuGet packages and builds its standalone web
image with the published `@ngbplatform/ui` package. The
[repository map](docs/start-here/repository-structure.md) lists the projects
and explains their responsibilities.

</details>

## Technology stack

| Area | Technologies |
| --- | --- |
| API and business logic | .NET 10, ASP.NET Core, C# |
| Data and migrations | PostgreSQL, Npgsql, Dapper, Evolve |
| Web client | Vue 3, TypeScript, Vite, Tailwind CSS |
| Identity and file storage | Keycloak, MinIO |
| Background jobs, logs, and health | Hangfire, Serilog, Seq, Watchdog |
| AI integration | MCP C# SDK, Microsoft.Extensions.AI |
| Local environments | Docker Compose |

## Getting started

### Create an application

Use the [quick start](#quick-start) to run an independent application from the
latest stable template. You can also [add a catalog and a validation rule](docs/guides/extend-external-application.md)
directly in .NET. See [application setup and first login](docs/architecture/external-app-upgrades.md#create-an-application)
for service addresses and startup checks.

### Upgrade an existing application

For the **3.4.0 → 3.5.0** transition, run the target CLI from the application
root once the target packages are published. Preview the plan first.

```sh
npm exec --ignore-scripts --package=@ngbplatform/cli@3.5.0 -- ngb upgrade --app . --to 3.5.0
```

Review the changes and resolve any local Kit conflicts before applying the plan.

```sh
npm exec --ignore-scripts --package=@ngbplatform/cli@3.5.0 -- ngb upgrade --app . --to 3.5.0 --apply
```

Test the updated application, then follow the [upgrade and deployment guide](docs/architecture/external-app-upgrades.md#migrate-340-to-350)
for backup and migration. For earlier releases, follow the
[supported transitions](docs/architecture/external-app-upgrades.md#compatibility-and-supported-transitions)
in order.

### Develop the platform locally

Use this checkout to work on the platform or its four demo applications.
Install the .NET 10 SDK, Node.js 24.19.x with npm, Docker Compose v2 with Linux
containers, and Bash. On Windows, use WSL2 for the shell scripts.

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
npm ci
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
- [Performance testing](performance-tests/README.md) covers k6 workloads for
  Property Management and smoke scenarios for Trade and Agency Billing.
- [FULL Certification](quality/external-consumer/README.md#run-a-new-candidate)
  checks a packaged candidate against independent applications and upgrades.
- [AI Kit Certification](quality/external-consumer/README.md#ai-kit-certification)
  runs the development scenarios with Claude Code and Codex.

</details>

## Documentation

- [Documentation home](https://docs.ngbplatform.com) and [platform introduction video](https://youtu.be/jeZZZaD8OoM)
- [Developer workflows](docs/guides/developer-workflows.md) and [platform extension points](docs/guides/platform-extension-points.md)
- [Public API reference](docs/reference/platform-api-surface.md) and [platform projects](docs/reference/platform-projects.md)
- [Changelog](CHANGELOG.md) and [release instructions](packaging/PUBLISHING.md)

## Contributing

See the [contribution guide](CONTRIBUTING.md) for the development workflow
and how to propose changes. Report security issues through the
[security policy](SECURITY.md).

## License

NGB Platform is licensed under the [Apache License 2.0](LICENSE).
