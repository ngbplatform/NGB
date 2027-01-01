# Communications performance profiles

These profiles exercise platform delivery, history and upgrades using Property Management and CRM as sample workloads. The `pm:communications:*` commands select the repository fixtures.

Run the commands from the repository root on a dedicated development machine with Bash, Git, Docker, .NET 10, Node and Grafana k6 on PATH. See [the pinned toolchain](../../../quality/external-consumer/toolchain.json). The CRM host restores the platform packages through [NuGet.config](../../../NuGet.config). Prepare a local feed matching the working tree using the [publishing guide](../../../packaging/PUBLISHING.md).

The runner starts disposable Testcontainers, creates its own users and binds the API and SMTP sink to loopback. Leave the normal PM environment files alone. Keep Docker local. The mail fixture accepts synthetic envelopes over STARTTLS and has no external relay. The real SMTP adapter uses the fixture certificate only in the test process.

## Commands

```bash
npm --prefix performance-tests ci
npm --prefix performance-tests run typecheck

npm --prefix performance-tests run pm:communications:queries
npm --prefix performance-tests run pm:communications:upgrade
npm --prefix performance-tests run pm:communications:delivery
npm --prefix performance-tests run pm:communications:load
npm --prefix performance-tests run pm:communications:stress
npm --prefix performance-tests run pm:communications:soak
```

For one sequential pass use `npm --prefix performance-tests run pm:communications:all`. It stops on the first failed profile. The three timed HTTP phases total 77 minutes, plus builds, container startup, seeding, controls, worker runs and drain. Normal PM commands and thresholds are unchanged.

| Profile | Input and measurements |
| --- | --- |
| `queries` | 10,000 and 100,000 email deliveries. Full cursor traversal, first and deep pages, recipient-only visibility, common, rare and absent substrings, then 100 SMS rows for mixed-provider health. Three warmups and 100 timed samples per repository query. k6 uses four VUs and 25 iterations each. Includes blocked sender prefixes through 100,000 and role sizes 1, 100, 2,000 and 2,001, with three warmups and 20 measurements per size. |
| `upgrade` | Two writers append legacy Outbox events while the production migrator upgrades the previous schema containing 100,000 pending events. Records write and commit time and verifies the exact pending count including warmup and control writes. |
| `delivery` | Warmup, then 400 messages per combination of one or two Jobs hosts and 0 or 250 ms SMTP delay. Batch 20, parallelism 4 per host. A separate 32-message case crosses the 24 starts/minute boundary. File cases use five 16 KiB snapshots and one 15 MiB snapshot with short and long queues. |
| `load` | 5 minutes at 4 iterations/s, one Jobs host. |
| `stress` | 12 minutes ramping from 2 to 4, 8 and 12 iterations/s, holding at 12 and returning to 2. Two Jobs hosts. |
| `soak` | 60 minutes at 2 iterations/s with two Jobs hosts and Keycloak token renewal. |

## Mixed workload

The [k6 scenario](../../ngb-property-management-perf/src/tests/communications-mixed.ts) uses the shared scenario context, HTTP client, authentication and summary formatter. Each iteration prepares and previews a PM payment reminder or tenant statement, submits the confirmed draft, searches history and reads Work Center. Every fifth iteration generates and downloads the statement workbook. One in ten replays the same reminder request ID and checks the receipt.

API, Jobs and the SMTP sink run in one .NET process. Worker hosts share the PM database. PM charges post against a separate lease so ordinary writes do not invalidate the confirmed statement. The [CRM side process](../../communications/CrmHost/Program.cs) posts quotes against a separate disposable database on the same machine. The control and mixed samples measure application service calls through commit. Each control uses three warmups and 100 measurements. The controls use the same build with Communications configured, before k6 starts. Compare like-for-like runs when evaluating a release against an older build.

Cleanup processes 25 expired, unbound snapshots during the HTTP phase and runs again every minute. Stress and soak interrupt SMTP from second 90 to 165, then disconnect worker access to MinIO from second 300 to 330. The PM API retains its storage connection. Recovery tracks only deliveries created before service restoration. Each measurement includes polling delay. The final comparison matches every persisted delivery ID and envelope against accepted SMTP messages, checks attachment counts and verifies the Outbox.

## Reading a run

The runner prints a unique directory under `performance-tests/artifacts/communications/`. Keep the artifacts with the source revision and working tree state. Run the same profile three times on the same machine and compare medians and spread. Use the same Docker resource limits and PostgreSQL image. The initial budgets below are local test gates. Validate the budgets against measured baselines before using them as release criteria.

| Artifact | What to inspect |
| --- | --- |
| `environment.txt`, `dependencies.json` | Toolchain, CPU, memory, Docker limits, Git state and .NET dependencies. The queries profile uses the test runner and produces `queries.log` and `queries.trx`. |
| `k6.json`, `k6.md` | HTTP checks, request errors, percentiles, dropped iterations and queued deliveries for mixed profiles. |
| `delivery.json`, `resources.jsonl` | Delivery throughput, backlog, oldest ready age, attempts, peak concurrency, temporary bytes, managed allocations, GC pauses, process CPU, RSS, handles, Npgsql command counts and sampled pool usage and pending requests. The matrix writes a directory per case. Samples cover the PM process including the test sink. Short peaks can fall between samples. |
| `recovery-seconds.json` | Time from restoring each dependency to clearing its pre-recovery backlog. |
| `pm-charge-*.json`, `crm-quote-*.json`, `cleanup.json` | Count, p50, p95, p99 and maximum duration. Compare each vertical with its own control. |
| `postgres.json`, `upgrade.json`, `legacy-*.json` | PostgreSQL waits logged after 100 ms in the PM or upgrade fixture, deadlocks, migration time, event counts and writer percentiles. No database queries or message bodies are exported by the resource monitor. |

The mixed profiles require successful checks, zero HTTP failures and dropped iterations, and successful completion of every send. The k6 thresholds set p95/p99 in milliseconds to 1,000/2,500 for prepare, 1,500/3,000 for preview and send, 3,000/6,000 for workbook generation and 1,000/2,000 for history and Work Center. PM and CRM posting p95 must stay within 1,500 ms. Each interrupted dependency must recover within 240 seconds. The final drain has a five-minute deadline.

A missing or duplicate envelope, unexpected recipient, unprocessed Outbox entry, unhealthy queue, connection timeout, deadlock, cleanup failure or worker concurrency violation fails the corresponding run. Review steady-state RSS, handle count, pending connections and the two large-file series for sustained growth even when all gates pass. The instrumentation reports sampled values and cumulative process counters. Durable storage growth and external SMTP delivery are outside these profiles.
