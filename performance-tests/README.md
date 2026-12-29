# NGB Performance Tests

This workspace contains the NGB performance testing stack for Grafana k6 and TypeScript.

```text
performance-tests/
  ngb-performance-tests-framework/   Reusable vertical-neutral k6 framework
  ngb-property-management-perf/      Property Management scenarios
  ngb-trade-perf/                    Trade smoke scaffold
  ngb-agency-billing-perf/           Agency Billing smoke scaffold
  scripts/                           Runners, diagnostics and offline analysis tools
  docs/performance/                  Reusable runbooks and comparison methodology
  artifacts/                         Disposable generated results (ignored by Git)
```

The framework is intentionally independent from the normal backend and frontend builds.
Type-checking, diagnostic tests and live k6 runs are local maintainer checks; there is
no GitHub Actions performance workflow. Live runs should target dedicated non-production
environments.

## Communications

[Isolated Communications profiles](docs/performance/communications.md) exercise PM HTTP traffic, Jobs delivery,
concurrent CRM posting and upgrade behavior. They use disposable fixtures and separate opt-in commands.

## Version and Compatibility

Match the major and minor version in the [workspace manifest](package.json)
to the platform release line. The shared framework and the three vertical
packages use the same version as the workspace. Each comparison may require
specific baseline and target versions. Check the workload's prerequisites
before running it.

The performance packages are private and use a separate build and test workflow.
Trade and Agency Billing provide smoke scenarios.

See the [performance test changelog](./CHANGELOG.md) for workload and validation changes.
When comparing runs, check workload configuration and dataset identity as well as versions.
Reusable tools and operating instructions are versioned. Run-specific reports and raw
results belong in ignored `artifacts/` and can be archived externally before cleanup.
See the [performance operations guide](docs/performance/README.md) for the storage
contract, diagnostic commands and comparison methodology.
The [standalone observability benchmark](docs/performance/diagnostics.md#observability-overhead)
compares PM modes A–F on freshly generated test data. Start at the repository
root with `./run-observability-performance.sh --check`.

## Quick Start

```bash
cd performance-tests
npm ci
npm run typecheck
cp ngb-property-management-perf/.env.example ngb-property-management-perf/.env.local
./scripts/run-k6.sh --env-file ngb-property-management-perf/.env.local --test ngb-property-management-perf/src/tests/smoke.ts
```

PowerShell:

```powershell
cd performance-tests
npm ci
npm run typecheck
Copy-Item ngb-property-management-perf/.env.example ngb-property-management-perf/.env.local
./scripts/run-k6.ps1 -EnvFile ngb-property-management-perf/.env.local -TestFile ngb-property-management-perf/src/tests/smoke.ts
```

## Projects

- [Framework README](./ngb-performance-tests-framework/README.md)
- [Property Management README](./ngb-property-management-perf/README.md)
- [Trade README](./ngb-trade-perf/README.md)
- [Agency Billing README](./ngb-agency-billing-perf/README.md)

## Scripts

- `npm run typecheck`
- `npm run pm:smoke`
- `npm run pm:baseline`
- `npm run pm:load`
- `npm run pm:stress`
- `npm run pm:spike`
- `npm run pm:soak`
- `npm run pm:business-day`
- `npm run pm:reporting-regression`
- `npm run pm:platform-read`
- `npm run pm:platform-read-capacity`
- `npm run pm:platform-mixed-capacity`
- `npm run pm:platform-breakpoint`
- `npm run pm:platform-reporting`
- `npm run pm:document-lifecycle`
- `npm run pm:audit`
- `npm run pm:maintenance`
- `npm run pm:concurrency`
- `npm run pm:write-heavy`
- `npm run pm:max`
- `npm run pm:all`

Use `scripts/run-k6.*` when you need `.env` loading, summary export, Grafana Cloud, or Prometheus remote write output.
Cloud mode runs on the current machine and uploads results with `k6 cloud run --local-execution --include-system-env-vars`,
so variables loaded from `.env.local` or `.env.write.local` are visible to the k6 script.
Both `run-k6.sh` and `run-k6.ps1` treat the env file as defaults: an already-set process
environment variable wins over the value in `.env.local` or `.env.write.local`.

`pm:all` is the standard read-mostly PM validation chain. `pm:write-heavy` is destructive,
uses `ngb-property-management-perf/.env.write.local`, and is intentionally excluded from
`pm:all`.

## Diagnostic Runs and Offline Analysis

Install Node.js 22.13 or newer and the locked dependencies with `npm ci`. On macOS/Linux:

```bash
npm run test:tooling
npm run pm:capacity:diagnostics -- --check
# macOS: run mixed capacity with writes and fresh posting, while preventing idle sleep.
caffeinate -i npm run pm:capacity:diagnostics
```

The preflight is read-only and does not run a k6 test. The load command saves an isolated
run directory under `artifacts/runs/`; the maintained tools and SQL live under `scripts/`.
See [diagnostic runs](docs/performance/diagnostics.md) for configuration, Linux commands,
interruption behavior and offline analysis, and [comparison methodology](docs/performance/comparison-methodology.md)
for valid before/after conclusions. These diagnostic profiles are opt-in and are not
added to `pm:all`.
