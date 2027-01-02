---
title: Run Locally
---

# Run Locally

For an application created with the NGB template, follow the
[starter setup](/architecture/external-app-upgrades#create-an-application).
For a checkout of the platform repository, choose a local development mode.

1. **full Docker Compose bootstrap** — fastest way to get a demo running end to end;
2. **hybrid manual development** — infrastructure in containers, .NET and UI projects started locally for debugging.

The examples below use **Property Management**. Trade and Agency Billing follow the same pattern
with their own compose and environment files. For CRM, follow [Start CRM](#start-crm).

Use the .NET 10 SDK and Docker Compose v2 with Linux containers. Local UI
development requires stable Node.js 26.x and npm 11.20.0 or later. Check both
`node --version` and `npm --version`. If your Node.js installation includes an
older npm, update npm before installing dependencies. Docker builds and platform
verification use Node.js 26.13.1. Bash examples run from the repository root unless stated
otherwise. On Windows, run package tooling in WSL2; certificate setup also has a
PowerShell example below.

## Option 1: Full Docker Compose bootstrap

### What the PM compose environment starts

The Property Management stack includes PostgreSQL and database bootstrap,
Keycloak and realm initialization, MinIO and bucket initialization, Migrator,
API, Background Jobs, Watchdog, the web client and pgAdmin. Seq receives
structured logs. The local Grafana stack receives metrics, traces and a copy
of the logs. Application startup does not depend on Grafana readiness.

### Environment file

The main environment file is:

```bash
.env.pm
```

It includes the local ports and demo credentials used by the stack. Important defaults include:

- Web: `http://localhost:5173`
- API HTTPS: `https://localhost:7071`
- Background Jobs HTTPS: `https://localhost:7074`
- Watchdog HTTPS: `https://localhost:7075`
- Keycloak public URL: `http://pm-keycloak.localhost:7012`
- Seq: `http://localhost:5342`
- Grafana: `http://127.0.0.1:3002`
- pgAdmin: `http://localhost:4882`

Demo user:

- email: `alex.carter@demo.ngbplatform.com`
- password: `DemoAdmin!2026`

### ⚠️ Windows note

Compose reads the `HOME` environment variable, not PowerShell's separate `$HOME` variable.
Set it in the session that launches Compose:

```powershell
$env:HOME = $env:USERPROFILE.Replace('\', '/')
```

For IDE launches, configure `HOME` in the run configuration, or persist it and restart the IDE:

```powershell
[System.Environment]::SetEnvironmentVariable('HOME', $env:USERPROFILE.Replace('\', '/'), 'User')
```

Export the PFX file as described under [HTTPS certificates](#https-certificates) before startup.

### Start the demo

From the repository root:

```bash
docker compose -f docker-compose.pm.yml --env-file .env.pm up --build
```

### Stop the demo

```bash
docker compose -f docker-compose.pm.yml --env-file .env.pm down
```

### Open the running services

- Web: `http://localhost:5173`
- API health: `https://localhost:7071/health`
- Background Jobs dashboard: `https://localhost:7074/hangfire`
- Watchdog UI: `https://localhost:7075/health-ui`
- Keycloak: `http://pm-keycloak.localhost:7012`
- Seq: `http://localhost:5342`
- Grafana: [NGB Platform Overview](http://127.0.0.1:3002/d/ngb-platform-overview)
- pgAdmin: `http://localhost:4882`

Grafana has its own local account. Use `GRAFANA_DEFAULT_ADMIN_NAME` and
`GRAFANA_DEFAULT_ADMIN_PASSWORD` from `.env.pm` on a fresh volume. The
[observability guide](../guides/observability.md) lists all four demo ports,
explains existing passwords and shows how to find a document action.

### What the compose migrator does

The PM compose stack runs the migrator container with this effective sequence:

1. migrate PM packs with `--modules pm --repair`;
2. run `seed-defaults`;
3. optionally run `seed-demo`.

That means a fresh local environment comes up already migrated and seeded.

## Start CRM

After setting up the HTTPS certificate, build the images from the repository root.
For a released version, the backend restores `NGB.Platform.*` from NuGet.org. The web build installs
`@ngbplatform/ui` from npm using the version and integrity in the CRM lockfile.

```bash
docker compose -f docker-compose.crm.yml --env-file .env.crm build --build-arg NUGET_CONFIG=NuGet.Registry.Config --build-arg NGB_PLATFORM_UI_TARBALL=
docker compose -f docker-compose.crm.yml --env-file .env.crm up -d --no-build
```

If the checkout is ahead of the registry, prepare matching local NuGet
and npm artifacts as described in `packaging/PUBLISHING.md` and use
`docker compose -f docker-compose.crm.yml --env-file .env.crm up -d --build`
with the default build arguments. CRM consumes `NGB.Platform.OpenTelemetry`
as a package. To inspect the result, open [CRM Grafana](http://127.0.0.1:3004)
and follow [Find a document action](../guides/observability.md#find-a-document-action).

## Option 2: Hybrid manual development

Use this mode when you want infrastructure bootstrapped quickly but want to debug the .NET or Vue apps locally.

### Step 1: Start infrastructure only

Start PostgreSQL, bootstrap, Keycloak, Seq and pgAdmin. Include the Grafana
service when you want to inspect telemetry from local .NET processes.

```bash
docker compose -f docker-compose.pm.yml --env-file .env.pm up -d \
  ngb.pm.postgres ngb.pm.postgres.bootstrap ngb.pm.keycloak.init \
  ngb.pm.keycloak ngb.pm.seq ngb.pm.pgadmin ngb.pm.grafana
```

### Step 2: Run the migrator locally

Create a connection string that matches `.env.pm`:

```bash
export NGB_PM_CONNECTION="Host=localhost;Port=5433;Database=ngb_pm;Username=ngb_pm_app;Password=Password(55)60-stronG-pm"
```

Run migrations:

```bash
dotnet run --project NGB.PropertyManagement.Migrator --   --connection "$NGB_PM_CONNECTION"   --modules pm   --repair
```

Seed defaults:

```bash
dotnet run --project NGB.PropertyManagement.Migrator --   seed-defaults   --connection "$NGB_PM_CONNECTION"
```

Seed demo data if needed:

```bash
dotnet run --project NGB.PropertyManagement.Migrator --   seed-demo   --connection "$NGB_PM_CONNECTION"   --dataset demo   --seed 20260412   --from 2024-01-01   --skip-if-dataset-exists true
```

### Step 3: Run backend hosts locally

You can run the PM API, Background Jobs, and Watchdog projects from your IDE or from the CLI. The exact local settings can be taken from `.env.pm`.

Typical environment variables you will need:

```bash
export ConnectionStrings__DefaultConnection="$NGB_PM_CONNECTION"
export KeycloakSettings__Issuer="http://pm-keycloak.localhost:7012/realms/ngb-demo"
export KeycloakSettings__RequireHttpsMetadata="false"
export Serilog__WriteTo__1__Args__serverUrl="http://localhost:5342"
```

To export from an IDE or local terminal, use the PM
[host process settings](../guides/observability.md#local-receiver).
The published HTTP receiver port is 24318. The container hostname
`ngb.pm.grafana` is only available inside the Compose network.

To create, update, deactivate, and reactivate users from the NGB UI, also configure the Keycloak Admin client for the API:

```bash
export KeycloakAdminClientSettings__BaseUrl="http://pm-keycloak.localhost:7012"
export KeycloakAdminClientSettings__Realm="ngb-demo"
export KeycloakAdminClientSettings__ClientId="<admin-client-id>"
export KeycloakAdminClientSettings__ClientSecret="<admin-client-secret>"
```

Application roles and permissions are stored in NGB, not in the Keycloak token. See [Security and Permissions](../platform/security-and-permissions.md).

Then run the hosts you need:

```bash
dotnet run --project NGB.PropertyManagement.Api
dotnet run --project NGB.PropertyManagement.BackgroundJobs
dotnet run --project NGB.PropertyManagement.Watchdog
```

### Step 4: Run the web client locally

From the UI workspace root:

```bash
cd ui
npm ci --strict-allow-scripts
npm run dev:pm-web
```

The UI workspace already exposes dedicated workspace scripts such as:

- `npm run dev:pm-web`
- `npm run dev:trade-web`
- `npm run dev:ab-web`
- `npm run dev:crm-web`

## Developer notes

### HTTPS certificates

Compose mounts `${HOME}/.aspnet/https` and uses `/https/servercert.pfx` by default. Trust and
export a development certificate, using the same password as `ASPNET_CERT_PASS` in `.env.*`.
Trusting the certificate alone does not create the mounted PFX file.

Bash:

```bash
dotnet dev-certs https --trust
mkdir -p "$HOME/.aspnet/https"
dotnet dev-certs https --export-path "$HOME/.aspnet/https/servercert.pfx" --password "<ASPNET_CERT_PASS>"
```

PowerShell:

```powershell
$env:HOME = $env:USERPROFILE.Replace('\', '/')
New-Item -ItemType Directory -Force "$env:HOME/.aspnet/https" | Out-Null
dotnet dev-certs https --trust
dotnet dev-certs https --export-path "$env:HOME/.aspnet/https/servercert.pfx" --password "<ASPNET_CERT_PASS>"
```

### Local hostname for Keycloak

Modern browsers generally resolve `*.localhost` correctly. If your environment does not, add a host entry manually:

```text
127.0.0.1 pm-keycloak.localhost
```

### Validation commands

From the repository root, restore the packages from NuGet.org before building and testing.

```bash
dotnet restore NGB.sln --configfile NuGet.Registry.Config
dotnet build NGB.sln --no-restore
dotnet test NGB.sln --no-build
```

From the UI workspace:

```bash
cd ui
npm ci --strict-allow-scripts
npm run test:all
```

## When to use which mode

Use **full Docker Compose** when you want a quick demo environment.

Use **hybrid manual development** when you are actively coding and want:

- debugger-friendly .NET hosts;
- quick restarts;
- local UI hot reload;
- containerized infrastructure with minimal setup.

That hybrid mode is usually the best day-to-day developer workflow.
