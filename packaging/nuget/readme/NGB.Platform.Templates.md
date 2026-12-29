# NGB.Platform.Templates

Install the latest stable template from NuGet and create an application.

```bash
dotnet new install NGB.Platform.Templates
dotnet new ngb -n MyBusinessApp
```

The generated README explains configuration, migration, Administrator bootstrap,
the AI Development Kit and deployment.

The starter includes API, a one-shot Migrator, Background Jobs and a Vue client.
PostgreSQL and Keycloak provide local infrastructure. The backend uses the
`NGB.Platform.*` packages from NuGet and the Vue client uses `@ngbplatform/ui` from npm.

The starter includes versioned Codex and Claude Code guidance, public contract
references, a shared CLI and backend, integration, frontend and browser tests.

To upgrade an existing 3.6.0 application, follow the
[3.6.0 → 3.7.0 migration guide](https://docs.ngbplatform.com/architecture/external-app-upgrades#migrate-3-6-0-to-3-7-0).
From the application root, preview the update with
`npm exec --ignore-scripts --package=@ngbplatform/cli@3.7.0 -- ngb upgrade --app . --to 3.7.0`.
Review the plan, then run the same command with `--apply`.
Reinstalling this template does not upgrade an existing application.

## Communications

Stop the old API and Jobs, run the 3.7.0 Migrator and start the matching hosts.
Existing In-App preferences are preserved. External delivery is opt-in.
See [Communications setup](https://docs.ngbplatform.com/guides/communications#configure-and-deploy).

## Observability

The starter includes Grafana on loopback port 5190. Application export is disabled by default. Set OBSERVABILITY_ENABLED=true in the private Compose environment and recreate the application containers to enable it. See [Getting Started with Observability](https://docs.ngbplatform.com/guides/observability).
