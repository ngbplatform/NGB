# Backend integration-test execution

PostgreSQL integration tests use one isolated container per xUnit collection. API and Runtime fixtures run production migrations once at startup and use Respawn for ordinary data resets.

The shared PostgreSQL fixture checks the forwarded Docker port with an unpooled Npgsql connection. Background Jobs startup tests for all four verticals check both the `postgres` maintenance database and the application database before starting the host. Transient connection failures are retried for up to 30 seconds per database. If that deadline expires or Ryuk fails to initialize, the fixture can start a fresh container, up to three attempts in total. This retry loop ends before migrations and application startup.

Tests that execute DDL or intentionally damage schema objects must use the project's `*Schema*Collection`. Those collections rebuild and migrate `public` between test cases. A missing relation during an ordinary Respawn reset fails fast with a message directing the test to the schema-changing collection.

Npgsql pooling remains enabled with connection reset-on-close. Temporary databases that are created and dropped inside a test intentionally opt out of pooling so no pooled connection can prevent `DROP DATABASE`.

CRM reporting tests use a compact deterministic seed. The production-volume CRM seed contract is marked as a volume test and is opt-in for ordinary local runs:

```bash
NGB_RUN_VOLUME_TESTS=true dotnet test NGB.CRM.Api.IntegrationTests/NGB.CRM.Api.IntegrationTests.csproj
```

The full backend coverage runner enables volume tests automatically.

## Backend coverage project roles

The runner evaluates each solution project with MSBuild in Release configuration.
It runs projects with `IsTestProject=true` and uses a direct `Microsoft.NET.Test.Sdk`
reference when that property is unset. Other projects with `NgbTestInfrastructure=true`
appear in `testInfrastructureProjects` in the JSON summary. This directory sets
the property for its helper processes through [Directory.Build.props](Directory.Build.props).

All remaining projects contribute their compiled sources to the 100% coverage
check. Coverlet and ReportGenerator use their evaluated assembly names. A file
linked into a production project remains in scope even if it lives in this directory.

## Object storage and browser integration

`MinioIntegrationFixture.cs` uses the generic Testcontainers builder with isolated credentials and the same bucket bootstrap as local Compose. Its default is the available third-party build `ghcr.io/coollabsio/minio:RELEASE.2025-10-15T17-29-55Z`, pinned to multi-platform digest `sha256:69b55a1c1c5dc285ce04db96689f5b2102317fc77a50680a1874ca6efd1c87f9`. Rider and `dotnet test` need no image override. Set `NGB_TEST_MINIO_IMAGE` only when explicitly testing another available image; the fixture never builds MinIO from source or silently substitutes a release.

Real Attachments & Notes browser scenarios run in the frontend gate. Playwright owns `NGB.PropertyManagement.TestHost`, which reuses the PM PostgreSQL/Keycloak fixtures and the shared MinIO fixture. The backend gate does not start Node or browsers. See the [Attachments & Notes guide](../../docs/architecture/attachments-and-notes.md#validation) for prerequisites and production-version validation requirements.

## Report performance regressions

`ReportPerformanceProbe.cs` and `ReportScaleAssertions.cs` support automated report tests. Explicit probes count Npgsql commands without requiring diagnostic output. Scale tests compare query counts across page sizes and validate complete XLSX exports; they do not depend on files produced by a local audit.

To collect optional SQL traces during an integration run, set `NGB_REPORT_AUDIT_DIR` to a fresh directory under the repository's ignored `artifacts/` directory, or to an external temporary directory. For example, from the repository root:

```bash
NGB_REPORT_AUDIT_DIR="$PWD/artifacts/reporting/pm-run" dotnet test NGB.PropertyManagement.Api.IntegrationTests/NGB.PropertyManagement.Api.IntegrationTests.csproj --filter 'FullyQualifiedName~Reports'
```

The probe creates the output directory and appends JSONL records containing SQL text, command counts and timing samples. It does not record bind values or connection strings. Allocation deltas are process-wide, and working-set samples are not per-request peak memory measurements. Use a new output directory for each run; do not commit generated results. CI runs can retain them as build artifacts.

Live reporting/load scenarios use the existing [performance testing workspace](../../performance-tests/README.md).

## Rider

`xunit.runner.json` is copied to every integration-test output directory and enables conservative collection parallelism with at most four threads. For a full-solution Rider run, set **Settings | Build, Execution, Deployment | Unit Testing | Maximum number of test runners to run in parallel** to `2` initially. Increase to `3` or `4` only when Docker has enough CPU and memory for the additional PostgreSQL and Keycloak containers.

Run the full coverage gate from the repository root with:

```bash
./run-backend-full-coverage.sh
```

The coverage runner executes two independent test projects concurrently by default. Override that bounded concurrency when appropriate:

```bash
NGB_BACKEND_COVERAGE_JOBS=3 ./run-backend-full-coverage.sh
```
