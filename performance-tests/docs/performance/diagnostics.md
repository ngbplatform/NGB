# Diagnostic runs

## Prerequisites

Use macOS or Linux, Node.js 22.13 or newer, Python 3.10 or newer for offline analysis,
Docker, k6, and PostgreSQL 17 or newer. Install the locked project dependencies with
`npm ci`. The PostgreSQL version requirement comes from `pg_stat_checkpointer`.
Ordinary Windows workloads remain available through `scripts/run-k6.ps1`; the diagnostic
runner uses POSIX process groups and `ps` and does not support Windows.

Use the existing dedicated local PM environment. API and PostgreSQL containers must
be running and, when a Docker health check is configured, healthy. No k6 process may already be running. The preflight checks
these conditions and read-only sampling before it permits load generation.

## Commands

Run from `performance-tests`:

```bash
# Read-only preflight: no API workload and no k6 test execution.
npm run pm:capacity:diagnostics -- --check

# macOS: prevent idle sleep throughout the benchmark.
caffeinate -i npm run pm:capacity:diagnostics

# Linux, or a host kept awake by another mechanism.
npm run pm:capacity:diagnostics

# Existing write-heavy workload with the same diagnostic collection.
npm run pm:write-heavy:diagnostics

# Other supported diagnostic profiles.
npm run pm:diagnostics -- --profile platform-read-capacity
npm run pm:diagnostics -- --profile platform-breakpoint
```

The wrapper enables **writes and fresh rent-charge posting** for mixed capacity and
write-heavy, and disables them for read capacity and breakpoint. Period close is
disabled in all four. Other workload settings come from the selected env file; the
wrapper does not modify scenario code or thresholds. Ordinary `pm:platform-mixed-capacity`
uses `.env.local` and may have writes disabled: it is not necessarily the same workload.

Mixed capacity uses 80, 160, 240 and 320 concurrent virtual users by default. Each level
has a 5-minute ramp and a 10-minute hold, followed by a final 5-minute ramp down: 65
minutes plus setup and graceful completion. Passing the highest stage establishes a
tested capacity point, not the maximum capacity. Write-heavy uses the duration/rates
already configured in `.env.write.local`; the accepted local profile is 30 minutes.

Breakpoint schedules 2, 4, 8, 12, 16, 24 and 32 iterations/second, with a 2-minute
ramp and a 5-minute hold per level, then a 3-minute ramp down: 52 minutes plus setup
and up to 75 seconds of graceful completion. It preallocates all 500 VUs before load
starts to avoid arrival gaps caused by growing the pool during measurement. The
zero-dropped-iterations gate remains strict. `NGB_BREAKPOINT_PRE_ALLOCATED_VUS`,
`NGB_BREAKPOINT_MAX_VUS` and `NGB_BREAKPOINT_GRACEFUL_STOP` can override these defaults;
check the env file and inherited environment for old settings before rerunning.

When comparing runs made with different VU allocation or graceful-stop settings,
record the configuration change and compare matching steady hold windows. Whole-run
averages include different completion tails, and fewer drops after preallocation
alone do not establish an application performance improvement. Confirm there are no
interrupted iterations in `run.log` and inspect load-generator CPU/RSS as well as
application/database resources.

To change the capacity schedule explicitly:

```bash
NGB_CAPACITY_VUS=80,160,240,320 \
NGB_CAPACITY_RAMP_DURATION=5m \
NGB_CAPACITY_HOLD_DURATION=10m \
NGB_CAPACITY_RAMP_DOWN_DURATION=5m \
npm run pm:capacity:diagnostics
```

## Configuration

Paths passed to the runner are relative to the `performance-tests` workspace, even if
`node /path/to/scripts/diagnostics/run.mjs` is invoked from another directory.

| Setting | Default / behavior |
| --- | --- |
| `--env-file` | PM `.env.write.local` for mixed capacity/write-heavy; `.env.local` otherwise |
| `--database-env-file` | `../.env.pm`; an existing local file, never sourced as shell code |
| `--dataset-id` | An operator-supplied restored snapshot identity; unknown/unrestored otherwise |
| `NGB_DIAGNOSTICS_API_CONTAINER` | `ngb.pm.api` |
| `NGB_DIAGNOSTICS_DB_CONTAINER` | `ngb.pm.postgres` |
| `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, `PGPASSWORD`, `PGSSLMODE` | Standard PostgreSQL connection settings, supplied by the environment or database env file |
| Existing compose env fallback | `POSTGRES_HOST_PORT`, `PM_DB_NAME`, `POSTGRES_ADMIN_USER`, `POSTGRES_ADMIN_PASSWORD` |

Process environment values override file values. Write/posting/period-close flags and
fresh posting mode are fixed by the selected diagnostic profile. Passwords are passed
only through the MCP child environment, never as command-line arguments. No credentials
are stored in tracked defaults. See the [database env template](../../scripts/diagnostics/.env.example).
The default connection is local without TLS; set `PGSSLMODE` appropriately for a remote
TLS-enabled test database. A restricted monitoring account with the necessary statistics
visibility is preferable to an administrator; account provisioning is outside this tool.

The bundled Postgres MCP server exposes only `sample_resources`, with no arguments and
no arbitrary SQL tool. It executes the tracked SELECT inside `BEGIN READ ONLY`, always
rolls back, and sets statement, lock and connection timeouts. A persistent MCP connection
avoids repeatedly loading an SDK from an npm cache. The SDK and driver are exact-version
project dependencies captured in `package-lock.json`.

## Output and interruption

Every invocation creates `artifacts/runs/<profile>-<UTC>-<unique-id>/`. The output path is
printed before the workload starts; concurrent invocations do not overwrite each other.

| File | Purpose |
| --- | --- |
| `run.json` | Lifecycle state, timestamps, process exit code, signal, diagnostic error count |
| `environment.json` | API/DB image identities, selected container resource limits, dataset identity, sample cadence |
| `summary.json`, `summary.md` | k6 aggregate metrics and workload configuration |
| `summary.manifest.json` | Revision, tracked diff hash, test hash, tool versions, non-secret workload settings |
| `samples.json.gz` | Timestamped k6 metric points for per-minute and per-stage analysis |
| `resources.jsonl` | Postgres MCP counters/locks, Docker CPU/memory, k6 CPU/RSS |
| `run.log` | Workload stdout/stderr |

Preflight-only runs contain diagnostic output and run state but no k6 summary or samples.
Files are private to the local user by default. Resource sampling is approximately every
5 seconds; Docker stats are sampled every third cycle. These are observations, not an
exhaustive trace: short waits may be missed. Database transactions are capped at 200 per
sample; query text is classified rather than exported. Docker 100% CPU is approximately
one core. Cluster-wide WAL/checkpoint counters may include other databases.

Ctrl+C or SIGTERM is forwarded to the workload process group; the wrapper waits for
cleanup, with a bounded forced-stop fallback. An interrupted run is not a valid baseline.
The k6 exit code is preserved for ordinary failures. A successful k6 run with incomplete
summary/manifest/time-series output or diagnostic gaps exits 2 and is marked failed for diagnostic completeness;
`run.json` retains the separate k6 exit code. A forced kill or host crash can leave saved
state at `running`; check sample freshness instead of assuming the process is alive.

```bash
python3 -B scripts/analysis/status.py artifacts/runs/<run-directory>
```

## Offline analysis and comparison

Run after the benchmark ends, to avoid competing with the load generator:

```bash
python3 -B scripts/analysis/analyze.py \
  --summary artifacts/runs/<run-directory>/summary.json \
  --samples artifacts/runs/<run-directory>/samples.json.gz \
  --resources artifacts/runs/<run-directory>/resources.jsonl \
  --output-dir artifacts/runs/<run-directory>/analysis

python3 -B scripts/analysis/compare.py \
  artifacts/runs/<old-run>/summary.json \
  artifacts/runs/<new-run>/summary.json \
  --output-dir artifacts/comparisons/<comparison-name>
```

The analyzer also accepts the old flat-file summaries and `.samples.json.gz` paths.
It checks total counts and HTTP percentiles against the summary, reports any mismatch,
keeps missing metrics unavailable, and suppresses counter deltas across resets. Hold
windows are derived from the saved stage configuration; no dates, fixed 30-minute
limit or hard-coded VU schedule are assumed. Stage timing is estimated from completed
iterations, and two seconds at each hold boundary are excluded. Stage alignment is
checked against sampled VUs for ramping-VU profiles. No maximum safe capacity is
inferred automatically from a threshold PASS.

The analyzer retains numeric latency arrays for exact percentiles, so memory use grows
with request count. Compressed raw JSON is streamed rather than loaded wholesale.
The comparison command requires two explicit baselines and emits English JSON/Markdown;
review its comparability warnings before accepting any speedup as a code effect.

## Observability overhead

Run the standalone benchmark from the repository root on an otherwise idle
Mac or Linux host. It is independent of FULL Certification and both coverage
suites. Install the performance workspace dependencies with `npm ci --prefix performance-tests`.
Use Python 3.10+, Node 22.13+, the .NET 10 SDK, k6, Git, OpenSSL, curl, tar
and local Docker with Compose. Use the repository PM configuration in
`.env.pm`. Image builds need access to the package registries.

Run the preflight check before measuring. Mode A requires the local baseline
Git tag specified by `BASE` in [stack.py](../../scripts/observability/stack.py).
Modes B–F build the working tree. The [runner](../../scripts/observability/run.py)
checks the target in `Directory.Build.props`.

```sh
./run-observability-performance.sh --check
./run-observability-performance.sh --quick
./run-observability-performance.sh --full
```

- `--check` checks tools and source identities and validates the six Compose
  configurations. It does not build images, start containers or send traffic.
- `--quick` runs one A–F series with the PM read-capacity profile, two users,
  a 10 s ramp, 90 s hold and 5 s ramp down per mode. This totals 10 min 30 s
  of load plus builds, seeding, warmup, cleanup and analysis. A single pair
  per comparison is exploratory.
- `--full` runs platform-read-capacity, platform-mixed-capacity, write-heavy
  (30 min), platform-reporting and document-lifecycle. Each profile runs
  A–F, F–A and A–F. Each capacity profile takes 65 min. Each of the two
  baseline profiles takes 5 min. The default 90 runs take 51 hours of scheduled
  load plus builds, seeding, warmup, cleanup and analysis. Reserve space for
  compressed k6 time series and Docker data. Keep the host awake, for example
  with `caffeinate -i ./run-observability-performance.sh --full` on macOS.
  Use `--full --pairs 5` for five rounds per profile.

Each measurement uses a separate Docker project with fresh volumes, loopback
ports and disposable credentials. The runner never restores a database snapshot.
The PM demo generator uses the same fixed parameters and date range throughout
one series. Compare the generated entity counts in `dataset.json`. Equal counts
do not establish identical database contents. Mixed and write-heavy fetch a
rent charge through the private PM API. Comparisons use a fingerprint of the
template dates and amount across generated UUIDs. Mixed, write-heavy and
document-lifecycle enable writes and posting only inside the disposable stack.
Do not point these workloads at a live tenant. The runner removes its own
containers and volumes on normal exit or handled interruption. Local build
images remain available for resume.

Results are in `performance-tests/artifacts/observability/<run-id>/`. Open
`report.html` for a running summary and `report.json` for the observations.
`state.json` holds the plan, source and configuration hashes, Docker image IDs,
versions, seed and checkpoints. Stop with Ctrl+C, then use the command printed
at startup, replacing RUN_ID with the original directory name.

```sh
./run-observability-performance.sh --full --resume RUN_ID
```

Resume checks the saved evidence and the input versions. It restarts an
interrupted measurement with a fresh seed and retains completed results,
including failed thresholds. Start a new series after changing the source,
configuration or images. Avoid competing loads or edits during measurements.

Both application versions use the same k6 harness, isolated infrastructure
and .NET startup probe. The runner builds the target version from the working
tree, including uncommitted changes to the selected source files.
The probe polls allocation, GC, CPU and memory counters every five seconds.
The relay forwards HTTP/protobuf OTLP traffic to local LGTM. Mode F adds
four seconds of latency, drops connections, then restores forwarding without
restarting the application. Compare those intervals against B and E at the
same steady load. `telemetry.jsonl` records the probes, LGTM storage and
container readings. `exports.json` counts requests, bytes, received and forwarded
spans and metric points by phase. It cannot measure data lost before the relay.

The runner sets `OBSERVABILITY_LOGS_ENABLED=false` even when `.env.pm`
enables it. The comparison covers metrics and tracing. Serilog and Seq
remain independent of the OTLP log switch. Measure the extra cost of
simultaneous Seq and Loki delivery separately if that is the deployment target.

| Mode | Host | Compare to | Throughput loss and P95 growth budget |
| --- | --- | --- | --- |
| A | Baseline checkout | Control | — |
| B | Target version with export disabled | A | 2% |
| C | Metrics only | B | 3% |
| D | Metrics and tracing, sampling ratio 0.1 | B | 5% |
| E | Metrics and tracing, sampling ratio 1.0 | B | 10% |
| F | E with a slow or unreachable receiver | B, E | Check errors, bounded resources and recovery |

Use analyze.py for stable intervals and compare.py for individual comparisons.
Supply matched k6 summaries with their adjacent manifests. For example, from
performance-tests, run the following command for the metrics-only comparison.

```sh
python3 -B scripts/analysis/observability.py B-C --pair b1.json c1.json --pair b2.json c2.json --pair b3.json c3.json
```

The tool retains both absolute results and all comparison warnings. It reports
median and range for valid pairs. It does not infer a release verdict from
aggregate HTTP data. Inspect per-operation sample counts and drops, repeat noisy
pairs and review F separately for slow, failed and restored export. These are
independent performance checks outside the certification matrix.

`INCOMPLETE` indicates a partial series and `QUICK` a completed setup check.
`FAIL` signals a failed workload, signal check or confirmed budget violation.
`INCONCLUSIVE` indicates insufficient evidence, mismatched data or a spread
too large for the budget. Both exit with code 1. Setup errors exit with code 2.
`REVIEW` means the full evidence is ready for manual inspection. Check P99,
GC, memory trends, database contention, generator saturation, forwarded signal
counts and automatic recovery before drawing conclusions. A fixed arrival
rate can cap observed throughput. Check latency under equal offered load and
use the capacity stages to evaluate sustainable throughput.
